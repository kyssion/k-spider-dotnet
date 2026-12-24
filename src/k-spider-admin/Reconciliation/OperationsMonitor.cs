using System.ComponentModel.DataAnnotations;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Common.Background;
using KSpider.Admin.Repository.Postgres;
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
internal sealed class OperationsQuery(PostgresOperationsRepository store, INodeDirectory nodes, IOptions<MonitoringOptions> options,
    IOptions<ReconciliationOptions> reconciliation)
{
    /// <summary>查询当前输入对应的详情写入故障。</summary>
    internal Task<List<DetailFaultView>> DetailFaultsAsync(long after, CancellationToken ct) => store.DetailFaultsAsync(after, ct);

    /// <summary>仅恢复与界面编号匹配且仍处于暂停的故障。</summary>
    internal Task<int> ResumeDetailAsync(long id, CancellationToken ct) => store.ResumeDetailAsync(id, ct);

    /// <summary>操作员核实来源等待要求后仅解除本次过期许可。</summary>
    internal Task<int> ResumeHostAsync(Guid id, CancellationToken ct) => store.ResumeHostAsync(id, ct);

    internal async Task<OperationsView> ReadAsync(CancellationToken ct, bool preview = true)
    {
        var online = nodes.GetOnlineNodes(NodeTypes.Crawler).Count;
        var metrics = await store.ReadAsync(options.Value.FailureThreshold, options.Value.SourceStaleHours,
            reconciliation.Value.InactivityTimeoutSeconds, preview, ct);
        var states = new Dictionary<string, string>(StringComparer.Ordinal);
        if (metrics.Incremental?.OldestReadyAt <= metrics.Now.AddHours(-options.Value.ArticleBacklogHours))
        {
            states.Add("article-age", $"文章积压已达 {options.Value.ArticleBacklogHours} 小时，请核对增量进度");
        }
        if (online == 0)
        {
            states.Add("offline", "无在线采集节点");
        }
        if (metrics.LastCycleAt is null || metrics.LastCycleAt < metrics.Now.AddSeconds(-options.Value.ProcessTimeoutSeconds))
        {
            states.Add("heartbeat", "周期加工未启动或心跳超时");
        }
        if (metrics.Pending >= options.Value.BacklogThreshold)
        {
            states.Add("backlog", "加工待办达到告警阈值");
        }
        if (metrics.Failed > 0)
        {
            states.Add("failed", "存在解析失败的文章");
        }
        if (metrics.Paused > 0)
        {
            states.Add("paused", "存在已暂停的重放，请排除存储故障后恢复");
        }
        if (metrics.Retrying > 0)
        {
            states.Add("retrying", "重放存储失败，等待重试");
        }
        if (metrics.OldestQueuedAt < metrics.Now.AddSeconds(-options.Value.ProcessTimeoutSeconds))
        {
            states.Add("queued", "重放作业长时间未完成");
        }
        if (metrics.OldestReadyReplay is { } replay && replay.ReadySince < metrics.Now.AddSeconds(-options.Value.ProcessTimeoutSeconds))
        {
            states.Add($"stalled:{replay.Id}", $"重放作业 #{replay.Id} 游标长时间未推进，最近编号 {replay.LastId}");
        }
        if (metrics.Faults > 0)
        {
            states.Add("fault", $"增量写入受阻 {metrics.Faults} 条，请核对存储错误与暂停状态");
        }
        if (metrics.DetailFaults > 0)
        {
            states.Add("detail", $"详情写入受阻 {metrics.DetailFaults} 条，请核对存储错误与暂停状态");
        }
        foreach (var id in metrics.InvalidTasks)
        {
            states.Add($"invalid:{id}", $"任务 #{id} 快照或派发信息异常，请核实后取消");
        }
        foreach (var (channelId, ids) in metrics.Conflicts)
        {
            states.Add($"conflict:{channelId}", $"渠道 {channelId} 在途任务冲突 #{string.Join("、#", ids)}，请核对后取消多余任务");
        }
        foreach (var wait in metrics.HostWaits)
        {
            states.Add($"host:{wait.Host}:{wait.ReviewId.HasValue}", wait.ReviewId.HasValue ? $"主机 {wait.Host} 许可释放未确认，请核对" : $"主机 {wait.Host} 冷却中");
        }
        foreach (var channel in metrics.Channels)
        {
            // 按最早排队时间独立告警，最新产出不能掩盖历史积压。
            if (channel.Active && channel.OldestPendingAt <= metrics.Now.AddHours(-options.Value.DetailBacklogHours))
            {
                states.Add($"age:{channel.ChannelId}", $"渠道 {channel.ChannelId} 详情积压已达 {options.Value.DetailBacklogHours} 小时");
            }
            if (channel.Stale)
            {
                states.Add($"stale:{channel.ChannelId}", $"渠道 {channel.ChannelId} 数据长时间未更新");
            }
            else if (channel.NoNewData)
            {
                states.Add($"quiet:{channel.ChannelId}", $"渠道 {channel.ChannelId} 长期无新增，检查重复覆盖或来源静默");
            }
            // 已知未写入的数量和到达扫描边界是独立信号，边界以外的条数未知。
            if (channel.Unlisted > 0)
            {
                states.Add($"unlisted:{channel.ChannelId}", $"渠道 {channel.ChannelId} 任务 #{channel.ReportTaskId} 有 {channel.Unlisted} 个新链接未保存，请核对列表保存上限");
            }
            if (channel.ScanCapped)
            {
                states.Add($"scan:{channel.ChannelId}", $"渠道 {channel.ChannelId} 任务 #{channel.ReportTaskId} 已达扫描上限，请检查采集间隔");
            }
            if (channel.DiscoveryLimitStreak >= options.Value.FailureThreshold)
            {
                states.Add($"limit:{channel.ChannelId}", $"渠道 {channel.ChannelId} 连续 {channel.DiscoveryLimitStreak} 轮达到列表保存上限，请检查保存预算与采集间隔");
            }
            if (channel.InvalidFailureCountDetails > 0)
            {
                states.Add($"count:{channel.ChannelId}", $"渠道 {channel.ChannelId} 有 {channel.InvalidFailureCountDetails} 条详情失败计数异常，请核对资源 #{channel.InvalidFailureCountSourceId}");
            }
            if (channel.InvalidRetryDetails > 0)
            {
                states.Add($"retry:{channel.ChannelId}", $"渠道 {channel.ChannelId} 有 {channel.InvalidRetryDetails} 条详情重试时间异常，请核对资源 #{channel.InvalidRetrySourceId}");
            }
            if (channel.BlockedDetails > 0)
            {
                states.Add($"blocked:{channel.ChannelId}", $"渠道 {channel.ChannelId} 有 {channel.BlockedDetails} 条待兼容节点回填，请核对适配器和域名");
            }
            if (channel.InactiveTaskId is long inactive)
            {
                states.Add($"inactive:{channel.ChannelId}", $"渠道 {channel.ChannelId} 任务 #{inactive} 长时间无进展");
            }
            if (channel.AbandonedTaskId is long abandoned && !channel.RepeatedFailure)
            {
                states.Add($"abandoned:{channel.ChannelId}", $"渠道 {channel.ChannelId} 最近任务 #{abandoned} 已放弃");
            }
            if (channel.RepeatedFailure)
            {
                states.Add($"repeat:{channel.ChannelId}", $"渠道 {channel.ChannelId} 连续采集失败");
            }
        }
        return new OperationsView(online, metrics.Pending, metrics.LastCycleAt, metrics.Failed, metrics.Queued,
            metrics.Channels, states.Values.ToList(), metrics.Paused, metrics.Retrying, metrics.OldestQueuedAt, metrics.Waiting, metrics.Unsupported, metrics.Faults, metrics.DetailFaults, metrics.HostWaits,
            metrics.OldestReadyReplay, metrics.Incremental)
        { AlertStates = states };
    }
}

/// <summary>只通知告警状态变化，减少持续异常期间的重复日志。</summary>
internal sealed partial class OperationsMonitor(OperationsQuery query, IOptions<MonitoringOptions> options,
    ILogger<OperationsMonitor> logger) : PeriodicBackgroundService(TimeSpan.FromSeconds(options.Value.IntervalSeconds), logger)
{
    private IReadOnlyDictionary<string, string> _previous = new Dictionary<string, string>();

    protected override async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        Publish((await query.ReadAsync(cancellationToken, preview: false)).AlertStates);
    }

    /// <summary>仅在成功读取完整快照后替换比较基准，瞬时查询失败不清空上次告警。</summary>
    internal void Publish(IReadOnlyDictionary<string, string> current)
    {
        // 同一对象的数量和游标只影响展示，退出告警集合时才发出恢复。
        foreach (var item in current.Keys.Except(_previous.Keys))
        {
            Warn(logger, current[item]);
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
