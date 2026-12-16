using Grpc.Core;
using KSpider.Crawler.Kernel;
using KSpider.Grpc.Execution;
using KSpider.Crawler.Adapter;
using KSpider.Grpc.Scheduler;

namespace KSpider.Crawler.Hosting;

/// <summary>节点启动时生成唯一身份，同一进程内的每次重连重发完整代码清单。</summary>
/// <param name="registry">与数据库同步共用的已验证注册表。</param>
/// <param name="domains">与网络入口共用的部署允许列表。</param>
public sealed class CrawlerRegistration(AdapterRegistry registry, CrawlDomains? domains = null)
{
    /// <summary>重启后使用新身份，不沿用旧进程的在线能力。</summary>
    public Guid NodeId { get; } = Guid.NewGuid();

    /// <summary>生成独立的 Connect 首帧，显式发送空清单以区别未上报的旧节点。</summary>
    public NodeMessage CreateMessage(string? deviceJson = null)
    {
        var capabilities = new AdapterCapabilities { ExecutionVersion = ChannelExecution.CurrentVersion };
        capabilities.AllowedHosts.AddRange((domains ?? new CrawlDomains()).Hosts.Order(StringComparer.Ordinal));
        capabilities.Codes.AddRange(registry.Entries.Select(entry => entry.Code));
        return new NodeMessage
        {
            Register = new Register
            {
                NodeId = NodeId.ToString("D"),
                NodeType = "crawler",
                DeviceJson = deviceJson ?? string.Empty,
                AdapterCapabilities = capabilities,
            },
        };
    }

    /// <summary>由执行引擎在能够接收任务后调用；只有注册确认与本节点匹配时才交回流所有权。</summary>
    /// <param name="client">连接到 admin 的生成客户端。</param>
    /// <param name="deviceJson">节点自报的硬件信息。</param>
    /// <param name="cancellationToken">连接生命周期。</param>
    /// <returns>已确认的双向流，调用方负责后续心跳、任务消费与释放。</returns>
    public async Task<AsyncDuplexStreamingCall<NodeMessage, AdminMessage>> ConnectAsync(
        Scheduler.SchedulerClient client,
        string? deviceJson,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        var call = client.Connect(cancellationToken: cancellationToken);
        try
        {
            await call.RequestStream.WriteAsync(CreateMessage(deviceJson), cancellationToken);
            if (!await call.ResponseStream.MoveNext(cancellationToken) ||
                !Guid.TryParse(call.ResponseStream.Current.RegisterAck?.NodeId, out var acknowledged) ||
                acknowledged != NodeId)
            {
                throw new InvalidOperationException("admin 未确认当前 crawler 注册");
            }

            return call;
        }
        catch
        {
            call.Dispose();
            throw;
        }
    }
}
