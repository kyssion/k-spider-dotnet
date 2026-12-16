using KSpider.Crawler.Adapter;
using KSpider.Crawler.Repository;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KSpider.Crawler.Hosting;

/// <summary>在其他 worker 启动前发布目录，同步失败时不允许进入接单阶段。</summary>
public sealed partial class AdapterStartup(
    AdapterRegistry registry,
    IAdapterCatalog catalog,
    ILogger<AdapterStartup> logger) : IHostedService
{
    /// <summary>空程序集允许启动，避免将演示数据注册到真实目录。</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var entries = registry.Entries;
        var changed = entries.Count == 0 ? 0 : await catalog.SynchronizeAsync(entries, cancellationToken);
        Synced(logger, entries.Count, changed);
    }

    /// <summary>节点退出时保留历史编码，能力按 admin 连接生命周期失效。</summary>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "本次发现 {Count} 个适配器，目录新增或更新 {Changed} 条")]
    private static partial void Synced(ILogger logger, int count, int changed);
}
