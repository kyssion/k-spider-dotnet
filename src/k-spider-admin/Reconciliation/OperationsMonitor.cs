using System.ComponentModel.DataAnnotations;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Common.Background;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KSpider.Admin.Reconciliation;

/// <summary>巡检阈值独立于采集重试，监控不得改变调度行为。</summary>
internal sealed class MonitoringOptions
{
    [Range(1, 86400)] public int IntervalSeconds { get; set; } = 60;
    [Range(1, 604800)] public int ProcessTimeoutSeconds { get; set; } = 300;
    [Range(1, 87600)] public int SourceStaleHours { get; set; } = 24;
    [Range(1, 87600)] public int DetailBacklogHours { get; set; } = 24;
    [Range(1, 87600)] public int ArticleBacklogHours { get; set; } = 24;
    [Range(1, int.MaxValue)] public int BacklogThreshold { get; set; } = 100;
    [Range(1, 100)] public int FailureThreshold { get; set; } = 3;
}

/// <summary>监控快照和周期告警共用一次规则判定，在线节点以连接目录为准。</summary>
internal sealed class OperationsQuery(PostgresOperationsRepository store, PostgresMonitorHistory history,
    PostgresOperationsRecovery recovery, INodeDirectory nodes, IOptions<MonitoringOptions> options,
    IOptions<ReconciliationOptions> reconciliation, ChannelRuntimeCache runtime)
{
    /// <summary>查询当前输入对应的详情写入故障。</summary>
    internal Task<List<DetailFaultView>> DetailFaultsAsync(long after, CancellationToken ct) => recovery.DetailFaultsAsync(after, ct);

    /// <summary>仅恢复与界面编号匹配且仍处于暂停的故障。</summary>
    internal Task<int> ResumeDetailAsync(long id, CancellationToken ct) => recovery.ResumeDetailAsync(id, ct);

    /// <summary>操作员核实来源等待要求后仅解除本次过期许可。</summary>
    internal Task<int> ResumeHostAsync(Guid id, CancellationToken ct) => recovery.ResumeHostAsync(id, ct);

    /// <summary>只响应人工查询，全量分组不进入后台巡检。</summary>
    internal Task<List<ChannelArticleQuality>> ArticleQualityAsync(CancellationToken ct) => store.ArticleQualityAsync(ct);

    /// <summary>页面读取不触发采样或清理。</summary>
    internal Task<List<MonitorPoint>> TrendsAsync(bool weekly, CancellationToken ct) => history.TrendsAsync(weekly, ct);

    /// <summary>仅后台巡检在发布告警后持久化汇总。</summary>
    internal Task SampleAsync(OperationsView view, CancellationToken ct) => history.SampleAsync(view, ct);

    /// <summary>各规则共享同一批连接快照及数据库时钟。</summary>
    internal async Task<OperationsView> ReadAsync(CancellationToken ct, bool preview = true)
    {
        var online = nodes.GetOnlineNodes(NodeTypes.Crawler);
        var limits = options.Value;
        var metrics = await store.ReadAsync(limits.FailureThreshold, limits.SourceStaleHours,
            reconciliation.Value.InactivityTimeoutSeconds, preview, ct);
        var alerts = OperationsAlerts.Evaluate(metrics, online.Count, limits, runtime);

        // 文本列表兼容旧客户端，必须与结构化告警使用相同的顺序和判定结果。
        return new OperationsView(online.Count, metrics.Pending, metrics.LastCycleAt, metrics.Failed, metrics.Queued,
            metrics.Channels, alerts.Select(alert => alert.Message).ToArray(), metrics.Paused, metrics.Retrying,
            metrics.OldestQueuedAt, metrics.Waiting, metrics.Unsupported, metrics.Faults, metrics.DetailFaults, metrics.HostWaits,
            metrics.OldestReadyReplay, metrics.Incremental)
        {
            AlertItems = alerts,
            SampledAt = metrics.Now,
            RunningTasks = online.Sum(node => (long)node.RunningTasks),
        };
    }
}

/// <summary>只通知告警状态变化，减少持续异常期间的重复日志。</summary>
internal sealed partial class OperationsMonitor(OperationsQuery query, IOptions<MonitoringOptions> options,
    ILogger<OperationsMonitor> logger) : PeriodicBackgroundService(TimeSpan.FromSeconds(options.Value.IntervalSeconds), logger)
{
    private IReadOnlyDictionary<string, string> _previous = new Dictionary<string, string>();

    protected override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var view = await query.ReadAsync(cancellationToken, preview: false);
        Publish(view.AlertItems.ToDictionary(item => item.Key, item => item.Message, StringComparer.Ordinal));
        // 写入失败由周期服务记录并在下轮重试，不影响已发布的告警与恢复状态。
        await query.SampleAsync(view, cancellationToken);
    }

    /// <summary>仅在成功读取完整快照后替换比较基准，瞬时查询失败不清空上次告警。</summary>
    internal void Publish(IReadOnlyDictionary<string, string> current)
    {
        // 选点原因变化需要新的处置提示，但未建单前不能误报恢复。其他规则仍按对象去重。
        foreach (var (key, message) in current)
        {
            if (!_previous.TryGetValue(key, out var previous) ||
                (key.StartsWith("schedule:", StringComparison.Ordinal) && previous != message))
            {
                Warn(logger, message);
            }
        }
        foreach (var item in _previous.Keys.Except(current.Keys))
        {
            Recovered(logger, _previous[item]);
        }
        _previous = current;
    }

    [LoggerMessage(1401, LogLevel.Warning, "运行告警 {Alert}")]
    private static partial void Warn(ILogger logger, string alert);

    [LoggerMessage(1402, LogLevel.Information, "运行恢复 {Alert}")]
    private static partial void Recovered(ILogger logger, string alert);
}
