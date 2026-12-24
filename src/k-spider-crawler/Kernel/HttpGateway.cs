using System.Collections.Concurrent;
using System.Net;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Kernel;

/// <summary>节点内按主机排队和间隔，轮次请求还须通过同库节点共享的冷却检查，失败时不切换身份或重试跳转。</summary>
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

    /// <summary>在归还主机许可前同步检查载荷，避免第二个节点错过响应内的访问限制。</summary>
    internal async Task<byte[]> GetAsync(Uri address, CancellationToken ct, CrawlRule? rule = null,
        RoundRepository? store = null, Action<byte[]>? inspect = null, Dispatch? dispatch = null)
    {
        if (!CrawlRule.IsPublicUrl(address) || !_domains.Hosts.Contains(address.Host))
        {
            throw new InvalidOperationException("当前节点未允许该请求地址");
        }
        var gate = _hosts.GetOrAdd(address.Host, static _ => new HostGate());
        // 其他轮次持有本机许可时保留短暂交接窗口，仍忙则把机会还给异域历史待办。
        if (!await gate.Mutex.WaitAsync(TimeSpan.FromMilliseconds(750), ct))
        {
            throw SourceFailure.Defer("主机正在执行其他请求，暂缓本轮访问");
        }
        try
        {
            var remaining = gate.Cooldown - clock.GetUtcNow();
            if (remaining > TimeSpan.Zero)
            {
                throw SourceFailure.Defer($"来源冷却中，剩余约 {Math.Ceiling(remaining.TotalSeconds)} 秒。上次失败原因：{gate.LastFailure}");
            }
            gate.LastFailure = null;
            var wait = gate.Next - clock.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, clock, ct);
            }
            ct.ThrowIfCancellationRequested();
            // 独立解析测试没有数据库。实际列表和所有历史详情均经同一轮次仓储申请许可。
            var host = address.Host.ToLowerInvariant();
            var token = store is null ? Guid.Empty : await store.AcquireHostAsync(host, ct);
            System.Net.Http.Headers.RetryConditionHeaderValue? retry = null;
            try
            {
                // 取消下行可能丢失。把复核放在本机与数据库两层等待之后，异常也须按原令牌归还许可。
                if (dispatch is not null)
                {
                    ArgumentNullException.ThrowIfNull(store);
                    await store.CheckOwnerAsync(dispatch, ct);
                }
                ct.ThrowIfCancellationRequested();
                gate.Next = clock.GetUtcNow().AddMilliseconds(rule?.IntervalMs ?? 1000);
                // 本机排队和冷却不计入渠道请求超时。
                using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
                request.CancelAfter(TimeSpan.FromSeconds(rule?.TimeoutSeconds ?? 30));
                // 错误响应无需读取正文。先读头以免超大或中断的限流页遮住 Retry-After。
                using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, request.Token);
                // HTTP 200 也可能在载荷检查时被判定受限。仅主机故障会使用此等待要求。
                retry = response.Headers.RetryAfter;
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    // 单篇移除不代表主机不可用。站点明确要求退避时仍服从 Retry-After。
                    if (retry is null && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    {
                        throw new InvalidDataException("发布页面不存在或已移除");
                    }
                    throw new HttpRequestException("来源未返回完整页面", null, response.StatusCode);
                }
                // 只读头模式不再自动限制正文。显式限制解压后的字节数并沿用同一个超时令牌。
                await response.Content.LoadIntoBufferAsync(Math.Min(client.MaxResponseContentBufferSize, MaxBytes), request.Token);
                var raw = await response.Content.ReadAsByteArrayAsync(request.Token);
                request.Token.ThrowIfCancellationRequested();
                SourceRestriction.Inspect(raw);
                inspect?.Invoke(raw);
                return raw;
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
            {
                gate.Cooldown = clock.GetUtcNow().AddMinutes(1);
                gate.LastFailure = "来源请求超时";
                throw new HttpRequestException(gate.LastFailure, ex);
            }
            catch (HttpRequestException ex)
            {
                gate.LastFailure = SourceFailure.Describe(ex);
                var now = clock.GetUtcNow();
                var until = retry?.Date ?? now.Add(retry?.Delta ?? TimeSpan.Zero);
                gate.Cooldown = until > now.AddMinutes(1) ? until : now.AddMinutes(1);
                throw;
            }
            finally
            {
                if (store is not null)
                {
                    await store.ReleaseHostAsync(host, token, gate.LastFailure, retry?.Delta, retry?.Date);
                    // 共享冷却取数据库时间，避免本地时钟偏移导致重复延迟。
                    gate.Cooldown = default;
                }
            }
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
