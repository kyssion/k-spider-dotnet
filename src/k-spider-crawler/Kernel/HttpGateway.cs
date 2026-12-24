using System.Collections.Concurrent;
using System.Net;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Kernel;

/// <summary>一个宿主内同一主机共用排队、间隔与冷却，失败时不切换身份或重试跳转。</summary>
internal sealed class HttpGateway(HttpClient client, TimeProvider clock, CrawlDomains? domains = null) : IDisposable
{
    private readonly CrawlDomains _domains = domains ?? new();
    // 只公开只读能力，回填预检不能替代实际请求前的再次验证。
    internal IReadOnlySet<string> Hosts => _domains.Hosts;

    private const int MaxBytes = 8 * 1024 * 1024;
    private readonly ConcurrentDictionary<string, HostGate> _hosts = new(StringComparer.OrdinalIgnoreCase);

    private sealed class HostGate : IDisposable
    {
        internal SemaphoreSlim Mutex { get; } = new(1, 1);
        internal DateTimeOffset Next { get; set; }
        internal DateTimeOffset Cooldown { get; set; }
        // 仅保留脱敏诊断，避免手动重试在冷却期内遮住首次失败的原因。
        internal string? LastFailure { get; set; }
        public void Dispose() => Mutex.Dispose();
    }

    internal static HttpClient CreateClient(CrawlDomains domains) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectCallback = domains.ConnectAsync,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = MaxBytes,
    };

    internal async Task<byte[]> GetAsync(Uri address, CancellationToken ct, CrawlRule? rule = null)
    {
        if (!CrawlRule.IsPublicUrl(address) || !_domains.Hosts.Contains(address.Host))
        {
            throw new InvalidOperationException("当前节点未允许该请求地址");
        }
        var gate = _hosts.GetOrAdd(address.Host, static _ => new HostGate());
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var remaining = gate.Cooldown - clock.GetUtcNow();
            if (remaining > TimeSpan.Zero)
            {
                throw SourceFailure.Reject($"来源冷却中，剩余约 {Math.Ceiling(remaining.TotalSeconds)} 秒。上次失败原因：{gate.LastFailure}");
            }
            gate.LastFailure = null;
            var wait = gate.Next - clock.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, clock, ct);
            }
            ct.ThrowIfCancellationRequested();
            gate.Next = clock.GetUtcNow().AddMilliseconds(rule?.IntervalMs ?? 1000);
            // 本机排队和冷却不计入渠道请求超时。
            using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
            request.CancelAfter(TimeSpan.FromSeconds(rule?.TimeoutSeconds ?? 30));
            using var response = await client.GetAsync(address, request.Token);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var retry = response.Headers.RetryAfter;
                // 单篇移除不代表主机不可用。站点明确要求退避时仍服从 Retry-After。
                if (retry is null && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    throw new InvalidDataException("发布页面不存在或已移除");
                }
                var now = clock.GetUtcNow();
                var until = retry?.Date ?? now.Add(retry?.Delta ?? TimeSpan.Zero);
                gate.Cooldown = until > now.AddMinutes(1) ? until : now.AddMinutes(1);
                throw new HttpRequestException("来源未返回完整页面", null, response.StatusCode);
            }
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            gate.Cooldown = clock.GetUtcNow().AddMinutes(1);
            gate.LastFailure = "来源请求超时";
            throw new HttpRequestException(gate.LastFailure, ex);
        }
        catch (HttpRequestException ex) when (gate.LastFailure is null)
        {
            // 冷却中的点击不能续期，也不能把自己的错误再次拼进下一条提示。
            gate.LastFailure = SourceFailure.Describe(ex);
            if (gate.Cooldown <= clock.GetUtcNow())
            {
                gate.Cooldown = clock.GetUtcNow().AddMinutes(1);
            }
            throw;
        }
        finally
        {
            gate.Mutex.Release();
        }
    }

    public void Dispose()
    {
        foreach (var gate in _hosts.Values)
        {
            gate.Dispose();
        }
    }
}
