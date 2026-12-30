using System.Net.Sockets;

namespace KSpider.Crawler.Kernel;

/// <summary>仅传递网关自行生成的安全说明。HTTP 客户端可能在外层异常拼入主机、请求参数等信息。</summary>
internal sealed class SourceFailure : Exception
{
    private readonly bool _beforeSend;

    private SourceFailure(string reason, bool beforeSend) : base(reason) => _beforeSend = beforeSend;

    /// <summary>限制页说明请求已经送达。其脱敏原因要传播给同主机的后续节点。</summary>
    internal static HttpRequestException Restricted(string reason) => new(reason, new SourceFailure(reason, false));

    /// <summary>主机尚未放行，不应把未发出的请求记到资源名下。</summary>
    internal static HttpRequestException Defer(string reason) => Reject(reason);

    /// <summary>本地冷却、连接前的地址拒绝和解析失败均未发出 HTTP 请求。连接回调的异常可能被多层包装。</summary>
    internal static bool WasDeferred(HttpRequestException error) =>
        error.GetBaseException() is SourceFailure { _beforeSend: true } || IsDnsFailure(error);

    /// <summary>连接回调可能只在最内层保留解析错误。诊断和是否扣次共用判据，收到 HTTP 状态码则已发出请求。</summary>
    private static bool IsDnsFailure(HttpRequestException error) =>
        error.StatusCode is null && (error.HttpRequestError == HttpRequestError.NameResolutionError ||
            error.GetBaseException() is SocketException
            {
                SocketErrorCode: SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData or SocketError.NoRecovery
            });

    /// <summary>保留 HttpRequestException 供上层执行冷却和中断本轮，内层标识允许展示的原因。</summary>
    internal static HttpRequestException Reject(string reason) => new(reason, new SourceFailure(reason, true));

    /// <summary>不透传底层异常文案。ConnectCallback 被包装后仍能识别节点主动拒绝的原因。</summary>
    internal static string Describe(HttpRequestException error)
    {
        if (error.GetBaseException() is SourceFailure failure)
        {
            return failure.Message;
        }
        if (error.StatusCode is { } status)
        {
            return $"来源响应 HTTP {(int)status}";
        }
        if (error.InnerException is OperationCanceledException)
        {
            return "来源请求超时";
        }
        if (IsDnsFailure(error))
        {
            return "来源 DNS 解析失败";
        }
        return error.HttpRequestError switch
        {
            HttpRequestError.SecureConnectionError => "来源 HTTPS 握手或证书校验失败",
            HttpRequestError.ConfigurationLimitExceeded => "来源响应超出客户端限制",
            HttpRequestError.ResponseEnded => "来源响应提前中断",
            HttpRequestError.ConnectionError => "无法连接来源服务器",
            _ => "来源网络请求失败",
        };
    }
}
