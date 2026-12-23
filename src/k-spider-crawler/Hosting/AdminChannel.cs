using System.Net;
using Grpc.Core;
using Grpc.Net.Client;
using KSpider.Grpc;

namespace KSpider.Crawler.Hosting;

/// <summary>明文仅允许本机，远程连接必须使用系统信任的证书。令牌随每次 RPC 发送。</summary>
internal static class AdminChannel
{
    internal static GrpcChannel Create(string address, string? token)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            uri.PathAndQuery != "/" || uri.Fragment.Length != 0)
        {
            throw new InvalidOperationException("请检查调度端点地址");
        }
        var options = new GrpcChannelOptions
        {
            MaxReceiveMessageSize = NodeTransport.MaxMessageBytes,
            MaxSendMessageSize = NodeTransport.MaxMessageBytes,
        };
        if (uri.Scheme == Uri.UriSchemeHttps && NodeTransport.ValidToken(token))
        {
            var bearer = CallCredentials.FromInterceptor((_, headers) =>
            {
                headers.Add("authorization", "Bearer " + token);
                return Task.CompletedTask;
            });
            options.Credentials = ChannelCredentials.Create(ChannelCredentials.SecureSsl, bearer);
        }
        else if (uri.Scheme != Uri.UriSchemeHttp || !string.IsNullOrEmpty(token) ||
                 !(uri.Host == "localhost" || IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip)))
        {
            throw new InvalidOperationException("远程调度必须使用 HTTPS 和有效的节点令牌，明文仅允许无令牌回环连接");
        }
        return GrpcChannel.ForAddress(uri, options);
    }
}
