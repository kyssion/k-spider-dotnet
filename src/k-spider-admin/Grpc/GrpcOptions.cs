using System.ComponentModel.DataAnnotations;

namespace KSpider.Admin.Grpc;

/// <summary>
///     gRPC 下行与探测超时配置。
/// </summary>
public sealed class GrpcOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Admin:Grpc";

    /// <summary>服务端 PFX 路径。空值只允许本地明文。</summary>
    public string? CertificatePath { get; set; }

    /// <summary>可选 PFX 密码，禁止写入仓库。</summary>
    public string? CertificatePassword { get; set; }

    /// <summary>节点共享凭据，仅用于 TLS 请求。</summary>
    public string? NodeToken { get; set; }

    /// <summary>单次下行写入超时（秒）；避免半死连接卡住调度/对账。</summary>
    [Range(1, 300)]
    public int SendTimeoutSeconds { get; set; } = 5;

    /// <summary>单次探测等待应答超时（秒）。</summary>
    [Range(1, 60)]
    public int ProbeTimeoutSeconds { get; set; } = 5;
}
