using System.Collections.Frozen;
using System.Net;
using System.Net.Sockets;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Kernel;

/// <summary>部署时确定的访问范围。注册与请求共享同一份只读集合，渠道不能自行扩大访问范围。</summary>
public sealed class CrawlDomains
{
    private readonly bool _allowFakeIp;

    /// <summary>未配置时沿用首条渠道。显式提供的集合完整替代默认值。</summary>
    public CrawlDomains(IEnumerable<string>? names = null, bool allowFakeIp = false)
    {
        _allowFakeIp = allowFakeIp;
        Hosts = (names ?? [ChannelExecution.StatsHost]).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        if (Hosts.Any(name => !CrawlRule.IsDomain(name)))
        {
            throw new InvalidOperationException("Crawler:AllowedHosts 只能包含完整域名");
        }
    }

    /// <summary>公开域名精确匹配，子域也需单独登记。</summary>
    public FrozenSet<string> Hosts { get; }

    // 直接连接本次校验过的地址，避免在校验和建连之间再次解析域名。
    internal async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        if (!Hosts.Contains(endpoint.Host) || endpoint.Port != 443)
        {
            throw SourceFailure.Reject("来源不在节点允许范围内");
        }
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct);
        var targets = SelectTargets(addresses);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(targets, endpoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>连接时只使用本次校验通过的地址。仅当没有可用地址时才报告映射或非公开地址错误。</summary>
    internal IPAddress[] SelectTargets(IPAddress[] addresses)
    {
        var targets = addresses.Where(CanConnect).ToArray();
        if (targets.Length > 0)
        {
            return targets;
        }
        if (addresses.Any(IsFakeIp))
        {
            throw SourceFailure.Reject("来源解析为代理映射地址，节点未启用 Crawler:AllowFakeIp，请先确认本机代理可信");
        }
        throw SourceFailure.Reject(addresses.Length == 0 ? "来源 DNS 未返回地址" : "来源 DNS 未返回允许的公开地址");
    }

    // 仅兼容部署方确认的透明 DNS 映射网段，不改变域名和 TLS 校验。
    internal bool CanConnect(IPAddress address) => IsPublic(address) || (_allowFakeIp && IsFakeIp(address));

    private static bool IsFakeIp(IPAddress address) => address.GetAddressBytes() is [198, 18 or 19, _, _];

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        var bytes = address.GetAddressBytes();
        if (bytes.Length == 16)
        {
            // 仅全局单播，排除文档、隧道及保留前缀。
            return (bytes[0] & 0xe0) == 0x20 && bytes is not [0x20, 0x02, ..]
                and not [0x20, 0x01, 0x0d, 0xb8, ..] and not [0x20, 0x01, 0, ..];
        }
        return bytes is not [0 or 10 or 127 or >= 224, ..]
            and not [100, >= 64 and <= 127, ..] and not [169, 254, ..] and not [172, >= 16 and <= 31, ..]
            and not [192, 168, ..] and not [192, 0, 0 or 2, ..] and not [192, 88, 99, ..]
            and not [198, 18 or 19, ..] and not [198, 51, 100, ..] and not [203, 0, 113, ..];
    }
}
