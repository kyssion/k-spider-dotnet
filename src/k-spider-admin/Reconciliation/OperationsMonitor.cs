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
internal sealed class OperationsQuery(PostgresOperationsRepository store, INodeDirectory nodes, IOptions<MonitoringOptions> options,
    IOptions<ReconciliationOptions> reconciliation, ChannelRuntimeCache runtime)
{
    /// <summary>查询当前输入对应的详情写入故障。</summary>
    internal Task<List<DetailFaultView>> DetailFaultsAsync(long after, CancellationToken ct) => store.DetailFaultsAsync(after, ct);

    /// <summary>仅恢复与界面编号匹配且仍处于暂停的故障。</summary>
    internal Task<int> ResumeDetailAsync(long id, CancellationToken ct) => store.ResumeDetailAsync(id, ct);

    /// <summary>操作员核实来源等待要求后仅解除本次过期许可。</summary>
    internal Task<int> ResumeHostAsync(Guid id, CancellationToken ct) => store.ResumeHostAsync(id, ct);

    /// <summary>只响应人工查询，全量分组不进入后台巡检。</summary>
    internal Task<List<ChannelArticleQuality>> ArticleQualityAsync(CancellationToken ct) => store.ArticleQualityAsync(ct);

    /// <summary>页面读取不触发采样或清理。</summary>
    internal Task<List<MonitorPoint>> TrendsAsync(bool weekly, CancellationToken ct) => store.TrendsAsync(weekly, ct);

    /// <summary>仅后台巡检在发布告警后持久化汇总。</summary>
    internal Task SampleAsync(OperationsView view, CancellationToken ct) => store.SampleAsync(view, ct);

    /// <summary>各规则共享同一批连接快照及数据库时钟。</summary>
    internal async Task<OperationsView> ReadAsync(CancellationToken ct, bool preview = true)
    {
        var online = nodes.GetOnlineNodes(NodeTypes.Crawler);
        var metrics = await store.ReadAsync(options.Value.FailureThreshold, options.Value.SourceStaleHours,
            reconciliation.Value.InactivityTimeoutSeconds, preview, ct);
        var alerts = new List<MonitorAlert>();

        // 延续原有去重键，级别只影响值守筛选，不参与告警触发与恢复。
        void Add(string key, string message, long? channelId = null, IReadOnlyList<long>? taskIds = null,
            long? jobId = null, long? sourceId = null, string? host = null, bool review = false)
        {
            var code = key.Split(':', 2)[0];
            var critical = review || code is "offline" or "heartbeat" or "paused" or "invalid" or "conflict"
                or "inactive" or "abandoned" or "repeat";
            alerts.Add(new(key, code, critical ? "critical" : "warning", message, channelId, taskIds, jobId, sourceId, host));
        }

        if (metrics.Incremental?.OldestReadyAt <= metrics.Now.AddHours(-options.Value.ArticleBacklogHours))
        {
            Add("article-age", $"文章积压已达 {options.Value.ArticleBacklogHours} 小时，请核对增量进度");
        }
        if (online.Count == 0)
        {
            Add("offline", "无在线采集节点");
        }
        if (metrics.LastCycleAt is null || metrics.LastCycleAt < metrics.Now.AddSeconds(-options.Value.ProcessTimeoutSeconds))
        {
            Add("heartbeat", "周期加工未启动或心跳超时");
        }
        if (metrics.Pending >= options.Value.BacklogThreshold)
        {
            Add("backlog", "加工待办达到告警阈值");
        }
        if (metrics.Failed > 0)
        {
            Add("failed", "存在解析失败的文章");
        }
        if (metrics.Paused > 0)
        {
            Add("paused", "存在已暂停的重放，请排除存储故障后恢复");
        }
        if (metrics.Retrying > 0)
        {
            Add("retrying", "重放存储失败，等待重试");
        }
        if (metrics.OldestQueuedAt < metrics.Now.AddSeconds(-options.Value.ProcessTimeoutSeconds))
        {
            Add("queued", "重放作业长时间未完成");
        }
        if (metrics.OldestReadyReplay is { } replay && replay.ReadySince < metrics.Now.AddSeconds(-options.Value.ProcessTimeoutSeconds))
        {
            Add($"stalled:{replay.Id}", $"重放作业 #{replay.Id} 游标长时间未推进，最近编号 {replay.LastId}", jobId: replay.Id);
        }
        if (metrics.Faults > 0)
        {
            Add("fault", $"增量写入受阻 {metrics.Faults} 条，请核对存储错误与暂停状态");
        }
        if (metrics.DetailFaults > 0)
        {
            Add("detail", $"详情写入受阻 {metrics.DetailFaults} 条，请核对存储错误与暂停状态");
        }
        foreach (var id in metrics.InvalidTasks)
        {
            Add($"invalid:{id}", $"任务 #{id} 快照或派发信息异常，请核实后取消", taskIds: [id]);
        }
        foreach (var (channelId, ids) in metrics.Conflicts)
        {
            Add($"conflict:{channelId}", $"渠道 {channelId} 在途任务冲突 #{string.Join("、#", ids)}，请核对后取消多余任务", channelId, ids);
        }
        foreach (var wait in metrics.HostWaits)
        {
            Add($"host:{wait.Host}:{wait.ReviewId.HasValue}", wait.ReviewId.HasValue ? $"主机 {wait.Host} 许可释放未确认，请核对" : $"主机 {wait.Host} 冷却中", host: wait.Host, review: wait.ReviewId.HasValue);
        }
        foreach (var channel in metrics.Channels)
        {
            // 在线连接和本轮实际可分配容量并不等价，沿用调度器最近一次选点及建单复核结果。
            if (channel.Active && runtime.GetWait(channel.ChannelId) is { } wait)
            {
                Add($"schedule:{channel.ChannelId}", $"渠道 {channel.ChannelId} 定时任务到期未建单，{wait}", channel.ChannelId);
            }
            // 按最早排队时间独立告警，最新产出不能掩盖历史积压。
            if (channel.Active && channel.OldestPendingAt <= metrics.Now.AddHours(-options.Value.DetailBacklogHours))
            {
                Add($"age:{channel.ChannelId}", $"渠道 {channel.ChannelId} 详情积压已达 {options.Value.DetailBacklogHours} 小时", channel.ChannelId);
            }
            if (channel.Stale)
            {
                Add($"stale:{channel.ChannelId}", $"渠道 {channel.ChannelId} 数据长时间未更新", channel.ChannelId);
            }
            else if (channel.NoNewData)
            {
                Add($"quiet:{channel.ChannelId}", $"渠道 {channel.ChannelId} 长期无新增，检查重复覆盖或来源静默", channel.ChannelId);
            }
            // 已知未写入的数量和到达扫描边界是独立信号，边界以外的条数未知。
            if (channel.Unlisted > 0)
            {
                Add($"unlisted:{channel.ChannelId}", $"渠道 {channel.ChannelId} 任务 #{channel.ReportTaskId} 有 {channel.Unlisted} 个新链接未保存，请核对列表保存上限", channel.ChannelId, channel.ReportTaskId is long reportId ? [reportId] : null);
            }
            if (channel.ScanCapped)
            {
                Add($"scan:{channel.ChannelId}", $"渠道 {channel.ChannelId} 任务 #{channel.ReportTaskId} 已达扫描上限，请检查采集间隔", channel.ChannelId, channel.ReportTaskId is long scanId ? [scanId] : null);
            }
            if (channel.DiscoveryLimitStreak >= options.Value.FailureThreshold)
            {
                Add($"limit:{channel.ChannelId}", $"渠道 {channel.ChannelId} 连续 {channel.DiscoveryLimitStreak} 轮达到列表保存上限，请检查保存预算与采集间隔", channel.ChannelId);
            }
            if (channel.InvalidFailureCountDetails > 0)
            {
                Add($"count:{channel.ChannelId}", $"渠道 {channel.ChannelId} 有 {channel.InvalidFailureCountDetails} 条详情失败计数异常，请核对资源 #{channel.InvalidFailureCountSourceId}", channel.ChannelId, sourceId: channel.InvalidFailureCountSourceId);
            }
            if (channel.InvalidRetryDetails > 0)
            {
                Add($"retry:{channel.ChannelId}", $"渠道 {channel.ChannelId} 有 {channel.InvalidRetryDetails} 条详情重试时间异常，请核对资源 #{channel.InvalidRetrySourceId}", channel.ChannelId, sourceId: channel.InvalidRetrySourceId);
            }
            if (channel.BlockedDetails > 0)
            {
                Add($"blocked:{channel.ChannelId}", $"渠道 {channel.ChannelId} 有 {channel.BlockedDetails} 条待兼容节点回填，请核对适配器和域名", channel.ChannelId);
            }
            if (channel.InactiveTaskId is long inactive)
            {
                Add($"inactive:{channel.ChannelId}", $"渠道 {channel.ChannelId} 任务 #{inactive} 长时间无进展", channel.ChannelId, [inactive]);
            }
            if (channel.AbandonedTaskId is long abandoned && !channel.RepeatedFailure)
            {
                Add($"abandoned:{channel.ChannelId}", $"渠道 {channel.ChannelId} 最近任务 #{abandoned} 已放弃", channel.ChannelId, [abandoned]);
            }
            if (channel.RepeatedFailure)
            {
                Add($"repeat:{channel.ChannelId}", $"渠道 {channel.ChannelId} 连续采集失败", channel.ChannelId);
            }
        }
        return new OperationsView(online.Count, metrics.Pending, metrics.LastCycleAt, metrics.Failed, metrics.Queued,
            metrics.Channels, alerts.Select(alert => alert.Message).ToArray(), metrics.Paused, metrics.Retrying, metrics.OldestQueuedAt, metrics.Waiting, metrics.Unsupported, metrics.Faults, metrics.DetailFaults, metrics.HostWaits,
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
