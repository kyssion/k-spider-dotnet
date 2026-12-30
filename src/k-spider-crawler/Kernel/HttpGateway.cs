using System.Collections.Concurrent;
using System.Net;
using KSpider.Crawler.Channel;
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

    /// <summary>生产请求必须同时提供许可仓储与派发身份。当前列表和历史详情都不能省略发送前复核。</summary>
    internal Task<byte[]> GetAsync(Uri address, IHostPermits store, Dispatch dispatch, CancellationToken ct,
        CrawlRule? rule = null, Action<byte[]>? inspect = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(dispatch);
        return GetCoreAsync(address, (store, dispatch), rule, inspect, ct);
    }

    /// <summary>独立解析测试不接数据库，仍执行地址限制、节点内排队与响应检查。</summary>
    internal Task<byte[]> GetLocalAsync(Uri address, CancellationToken ct, CrawlRule? rule = null, Action<byte[]>? inspect = null) =>
        GetCoreAsync(address, null, rule, inspect, ct);

    private async Task<byte[]> GetCoreAsync(Uri address, (IHostPermits Store, Dispatch Dispatch)? round,
        CrawlRule? rule, Action<byte[]>? inspect, CancellationToken ct)
    {
        if (!CrawlRule.IsPublicUrl(address) || !_domains.Hosts.Contains(address.Host))
        {
            throw new InvalidOperationException("当前节点未允许该请求地址");
        }
        var gate = _hosts.GetOrAdd(address.Host, static (host, time) => new HostGate(host.ToLowerInvariant(), time), clock);
        // 排队失败不属于来源故障。进入后即使取消或换代，也要按取得的原令牌归还。
        await using var permit = await gate.EnterAsync(round?.Store, ct);
        try
        {
            if (round is { } owner)
            {
                await owner.Store.CheckOwnerAsync(owner.Dispatch, ct);
            }
            ct.ThrowIfCancellationRequested();
            gate.StartRequest(rule?.IntervalMs ?? 1000);
            return await SendAsync(address, rule?.TimeoutSeconds ?? 30, permit, inspect, ct);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            const string reason = "来源请求超时";
            permit.Fail(reason, timedOut: true);
            throw new HttpRequestException(reason, ex);
        }
        catch (HttpRequestException ex)
        {
            permit.Fail(SourceFailure.Describe(ex));
            throw;
        }
    }

    /// <summary>请求超时只覆盖实际访问。载荷检查须在许可内完成，防止第二个节点错过正文中的限制。</summary>
    private async Task<byte[]> SendAsync(Uri address, int timeoutSeconds, HostGate.Permit permit,
        Action<byte[]>? inspect, CancellationToken ct)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        request.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        // 错误响应无需读取正文。先读头以免超大或中断的限流页遮住 Retry-After。
        using var response = await client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, request.Token);
        // HTTP 200 也可能在载荷检查时被判定受限。仅主机故障会使用此等待要求。
        permit.RetryAfter = response.Headers.RetryAfter;
        if (response.StatusCode != HttpStatusCode.OK)
        {
            // 单篇移除不代表主机不可用。站点明确要求退避时仍服从 Retry-After。
            if (permit.RetryAfter is null && response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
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

    /// <summary>每个主机各自持有本机信号量，客户端生命周期由宿主管理。</summary>
    public void Dispose()
    {
        foreach (var gate in _hosts.Values)
        {
            gate.Dispose();
        }
    }
}
