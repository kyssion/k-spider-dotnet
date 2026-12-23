namespace KSpider.Grpc;

/// <summary>调度流两端共用传输限制，令牌只由部署环境提供。</summary>
public static class NodeTransport
{
    /// <summary>原文走数据库，调度消息只携带控制信息。</summary>
    public const int MaxMessageBytes = 4 * 1024 * 1024;

    /// <summary>限制可用于请求头的部署令牌，禁止空白和控制字符。</summary>
    public static bool ValidToken(string? token) =>
        token is { Length: >= 32 and <= 128 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
