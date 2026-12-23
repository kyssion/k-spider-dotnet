using System.Net;
using KSpider.Admin.Grpc;
using KSpider.Grpc;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace KSpider.Admin.Hosting;

/// <summary>
///     配置 REST 与 gRPC 的分离监听端点。
/// </summary>
public static class KestrelEndpointConfiguration
{
    /// <summary>
    ///     按 Admin:Endpoints 配置绑定 HTTP/1.1 与 HTTP/2 端口。
    /// </summary>
    /// <param name="context">宿主构建上下文。</param>
    /// <param name="options">Kestrel 选项。</param>
    public static void Configure(WebHostBuilderContext context, KestrelServerOptions options)
    {
        // 每次启动重新读取配置，部署方可用环境变量覆盖绑定地址与端口。
        var endpoints = context.Configuration
            .GetSection(AdminEndpointsOptions.SectionName)
            .Get<AdminEndpointsOptions>() ?? new AdminEndpointsOptions();

        // 明文 Kestrel 无法在同一端口可靠协商 HTTP/1.1 与 h2c gRPC，必须拆成两个监听。
        if (endpoints.RestPort == endpoints.GrpcPort)
        {
            throw new InvalidOperationException("REST 与 gRPC 不能使用同一端口");
        }

        var grpc = context.Configuration.GetSection(GrpcOptions.SectionName).Get<GrpcOptions>() ?? new GrpcOptions();
        var address = IPAddress.Parse(endpoints.BindAddress);
        var nodeAddress = IPAddress.Parse(endpoints.GrpcBindAddress ?? endpoints.BindAddress);
        // 禁止额外监听器绕过端口隔离。配置不完整时在启动前失败，绝不降级为明文。
        if (!IPAddress.IsLoopback(address) || context.Configuration.GetSection("Kestrel:Endpoints").Exists())
        {
            throw new InvalidOperationException("管理端只允许回环地址，请通过 Admin:Endpoints 单独配置节点端口");
        }
        var tls = !string.IsNullOrWhiteSpace(grpc.CertificatePath);
        if (tls ? !NodeTransport.ValidToken(grpc.NodeToken) :
            !IPAddress.IsLoopback(nodeAddress) || !string.IsNullOrEmpty(grpc.NodeToken) ||
            !string.IsNullOrEmpty(grpc.CertificatePassword) || !string.IsNullOrEmpty(grpc.CertificatePath))
        {
            throw new InvalidOperationException("请同时配置节点 TLS 证书和有效令牌，只有回环允许无凭据明文");
        }

        options.Listen(address, endpoints.RestPort, listen => listen.Protocols = HttpProtocols.Http1);
        options.Listen(nodeAddress, endpoints.GrpcPort, listen =>
        {
            listen.Protocols = HttpProtocols.Http2;
            if (tls)
            {
                listen.UseHttps(grpc.CertificatePath!, grpc.CertificatePassword);
            }
        });
    }
}
