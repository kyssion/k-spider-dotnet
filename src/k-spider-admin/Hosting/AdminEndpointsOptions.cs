using System.ComponentModel.DataAnnotations;

namespace KSpider.Admin.Hosting;

/// <summary>
///     admin REST / gRPC 监听配置。
/// </summary>
/// <remarks>
///     REST 与 gRPC 必须使用不同端口（明文单端口无法可靠同时协商 HTTP/1.1 与 h2c gRPC）。
/// </remarks>
public sealed class AdminEndpointsOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Admin:Endpoints";

    /// <summary>匿名管理端始终限制在本机。</summary>
    [Required(AllowEmptyStrings = false)]
    public string BindAddress { get; set; } = "127.0.0.1";

    /// <summary>节点独立监听地址，缺省时沿用管理端回环地址。</summary>
    public string? GrpcBindAddress { get; set; }

    /// <summary>REST HTTP/1.1 端口。</summary>
    [Range(1, 65535)]
    public int RestPort { get; set; } = 5094;

    /// <summary>gRPC HTTP/2 端口。</summary>
    [Range(1, 65535)]
    public int GrpcPort { get; set; } = 5095;
}
