using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;

namespace KSpider.Admin.Reconciliation;

/// <summary>面向单次巡检快照的规则。告警状态的跨轮去重与恢复由 OperationsMonitor 负责。</summary>
internal static class OperationsAlerts
{
    /// <summary>沿用服务、任务与主机、渠道的输出顺序。所有时间边界均以本次数据库时钟计算。</summary>
    internal static IReadOnlyList<MonitorAlert> Evaluate(PostgresOperationsRepository.Metrics metrics, int onlineNodes,
        MonitoringOptions limits, ChannelRuntimeCache runtime)
    {
        var alerts = new List<MonitorAlert>();
        AddServiceAlerts(alerts, metrics, onlineNodes, limits);
        AddTaskAndHostAlerts(alerts, metrics);

        var backlogCutoff = metrics.Now.AddHours(-limits.DetailBacklogHours);
        foreach (var channel in metrics.Channels)
        {
            AddChannelAlerts(alerts, channel, backlogCutoff, limits, runtime);
        }
        return alerts;
    }

    /// <summary>键的首段是客户端筛选码，后续各段只用于区分对象，消息变化不改变去重键。</summary>
    private static MonitorAlert Create(string key, string message, long? channelId = null,
        IReadOnlyList<long>? taskIds = null, long? jobId = null, long? sourceId = null, string? host = null, bool review = false)
    {
        var separator = key.IndexOf(':');
        var code = separator < 0 ? key : key[..separator];
        var critical = review || code is "offline" or "heartbeat" or "paused" or "invalid" or "conflict"
            or "inactive" or "abandoned" or "repeat";
        return new MonitorAlert(key, code, critical ? "critical" : "warning", message, channelId, taskIds, jobId, sourceId, host);
    }

    /// <summary>心跳与作业超时使用严格小于，积压年龄在到达阈值时即告警。</summary>
    private static void AddServiceAlerts(List<MonitorAlert> alerts, PostgresOperationsRepository.Metrics metrics,
        int onlineNodes, MonitoringOptions limits)
    {
        var timeoutCutoff = metrics.Now.AddSeconds(-limits.ProcessTimeoutSeconds);
        if (metrics.Incremental?.OldestReadyAt <= metrics.Now.AddHours(-limits.ArticleBacklogHours))
        {
            alerts.Add(Create("article-age", $"文章积压已达 {limits.ArticleBacklogHours} 小时，请核对增量进度"));
        }
        if (onlineNodes == 0)
        {
            alerts.Add(Create("offline", "无在线采集节点"));
        }
        if (metrics.LastCycleAt is null || metrics.LastCycleAt < timeoutCutoff)
        {
            alerts.Add(Create("heartbeat", "周期加工未启动或心跳超时"));
        }
        if (metrics.Pending >= limits.BacklogThreshold)
        {
            alerts.Add(Create("backlog", "加工待办达到告警阈值"));
        }
        if (metrics.Failed > 0)
        {
            alerts.Add(Create("failed", "存在解析失败的文章"));
        }
        if (metrics.Paused > 0)
        {
            alerts.Add(Create("paused", "存在已暂停的重放，请排除存储故障后恢复"));
        }
        if (metrics.Retrying > 0)
        {
            alerts.Add(Create("retrying", "重放存储失败，等待重试"));
        }
        if (metrics.OldestQueuedAt < timeoutCutoff)
        {
            alerts.Add(Create("queued", "重放作业长时间未完成"));
        }
        if (metrics.OldestReadyReplay is { } replay && replay.ReadySince < timeoutCutoff)
        {
            alerts.Add(Create($"stalled:{replay.Id}", $"重放作业 #{replay.Id} 游标长时间未推进，最近编号 {replay.LastId}", jobId: replay.Id));
        }
        if (metrics.Faults > 0)
        {
            alerts.Add(Create("fault", $"增量写入受阻 {metrics.Faults} 条，请核对存储错误与暂停状态"));
        }
        if (metrics.DetailFaults > 0)
        {
            alerts.Add(Create("detail", $"详情写入受阻 {metrics.DetailFaults} 条，请核对存储错误与暂停状态"));
        }
    }

    /// <summary>任务告警保留关联编号。主机冷却和需要人工核对的许可必须使用不同的去重键。</summary>
    private static void AddTaskAndHostAlerts(List<MonitorAlert> alerts, PostgresOperationsRepository.Metrics metrics)
    {
        foreach (var id in metrics.InvalidTasks)
        {
            alerts.Add(Create($"invalid:{id}", $"任务 #{id} 快照或派发信息异常，请核实后取消", taskIds: [id]));
        }
        foreach (var (channelId, ids) in metrics.Conflicts)
        {
            alerts.Add(Create($"conflict:{channelId}", $"渠道 {channelId} 在途任务冲突 #{string.Join("、#", ids)}，请核对后取消多余任务", channelId, ids));
        }
        foreach (var wait in metrics.HostWaits)
        {
            var review = wait.ReviewId.HasValue;
            var message = review ? $"主机 {wait.Host} 许可释放未确认，请核对" : $"主机 {wait.Host} 冷却中";
            alerts.Add(Create($"host:{wait.Host}:{review}", message, host: wait.Host, review: review));
        }
    }

    /// <summary>按渠道和规则去重，任务与资源编号只负责定位本次异常。</summary>
    private static void AddChannelAlerts(List<MonitorAlert> alerts, ChannelHealth channel, DateTime backlogCutoff,
        MonitoringOptions limits, ChannelRuntimeCache runtime)
    {
        var id = channel.ChannelId;
        void Add(string code, string message, long? taskId = null, long? sourceId = null) =>
            alerts.Add(Create($"{code}:{id}", $"渠道 {id} {message}", id, taskId is long task ? [task] : null, sourceId: sourceId));

        // 在线连接和本轮实际可分配容量并不等价，沿用调度器最近一次选点及建单复核结果。
        if (channel.Active && runtime.GetWait(id) is { } wait)
        {
            Add("schedule", $"定时任务到期未建单，{wait}");
        }
        // 按最早排队时间独立告警，最新产出不能掩盖历史积压。
        if (channel.Active && channel.OldestPendingAt <= backlogCutoff)
        {
            Add("age", $"详情积压已达 {limits.DetailBacklogHours} 小时");
        }
        if (channel.Stale)
        {
            Add("stale", "数据长时间未更新");
        }
        else if (channel.NoNewData)
        {
            Add("quiet", "长期无新增，检查重复覆盖或来源静默");
        }
        // 已知未写入的数量和到达扫描边界是独立信号，边界以外的条数未知。
        if (channel.Unlisted > 0)
        {
            Add("unlisted", $"任务 #{channel.ReportTaskId} 有 {channel.Unlisted} 个新链接未保存，请核对列表保存上限", channel.ReportTaskId);
        }
        if (channel.ScanCapped)
        {
            Add("scan", $"任务 #{channel.ReportTaskId} 已达扫描上限，请检查采集间隔", channel.ReportTaskId);
        }
        if (channel.DiscoveryLimitStreak >= limits.FailureThreshold)
        {
            Add("limit", $"连续 {channel.DiscoveryLimitStreak} 轮达到列表保存上限，请检查保存预算与采集间隔");
        }
        if (channel.InvalidFailureCountDetails > 0)
        {
            Add("count", $"有 {channel.InvalidFailureCountDetails} 条详情失败计数异常，请核对资源 #{channel.InvalidFailureCountSourceId}", sourceId: channel.InvalidFailureCountSourceId);
        }
        if (channel.InvalidRetryDetails > 0)
        {
            Add("retry", $"有 {channel.InvalidRetryDetails} 条详情重试时间异常，请核对资源 #{channel.InvalidRetrySourceId}", sourceId: channel.InvalidRetrySourceId);
        }
        if (channel.BlockedDetails > 0)
        {
            Add("blocked", $"有 {channel.BlockedDetails} 条待兼容节点回填，请核对适配器和域名");
        }
        if (channel.InactiveTaskId is long inactive)
        {
            Add("inactive", $"任务 #{inactive} 长时间无进展", inactive);
        }
        // 连续失败已经覆盖最近一次放弃，避免同一渠道产生两条处置提示。
        if (channel.RepeatedFailure)
        {
            Add("repeat", "连续采集失败");
        }
        else if (channel.AbandonedTaskId is long abandoned)
        {
            Add("abandoned", $"最近任务 #{abandoned} 已放弃", abandoned);
        }
    }
}
