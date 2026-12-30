using System.Data;
using System.Data.Common;
using KSpider.Admin.Common.Scheduling;
using KSpider.Admin.Repository.Models;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>集中映射汇总与渠道列。转换只使用同一条聚合查询返回的数据和数据库时间。</summary>
internal sealed partial class PostgresOperationsRepository
{
    /// <summary>巡检将采样时间减去宽限期，以实际产出为基准，不使用渠道编辑时间。</summary>
    internal static bool IsStale(string? json, DateTime now, DateTime baseline, int hours)
    {
        if (json is null)
        {
            return false;
        }
        try
        {
            // 在宽限截止时刻复用调度器的间隔、时区和夏令时判定。渠道编辑不能刷新采集基准。
            return ScheduleRule.Parse(json).IsDue(now.AddHours(-hours), baseline);
        }
        catch (FormatException)
        {
            // 非法历史配置不能使整页监控不可用，也不应掩盖没有产出的渠道。
            return baseline < now.AddHours(-hours);
        }
    }

    /// <summary>按列名取可空指标。未知值与零含义不同，例如旧心跳没有分组统计。</summary>
    private static T? Optional<T>(DbDataReader row, string column) where T : struct
    {
        var ordinal = row.GetOrdinal(column);
        return row.IsDBNull(ordinal) ? null : row.GetFieldValue<T>(ordinal);
    }

    /// <summary>排队不等于就绪。全部作业仍在退避时，不能构造一个虚假的就绪时间。</summary>
    private static ReadyReplayView? ReadReadyReplay(DbDataReader row) =>
        row.IsDBNull("ready_id") ? null : new ReadyReplayView(
            row.GetInt64("ready_id"), row.GetInt64("last_id"),
            Optional<DateTime>(row, "last_progress_at"), row.GetDateTime("ready_since"));

    /// <summary>三类计数必须来自同一次完整心跳，不能把旧版缺失的类别补为零。</summary>
    private static IncrementalView? ReadIncremental(DbDataReader row)
    {
        if (row.IsDBNull("fresh_pending") || row.IsDBNull("upgrade_pending") || row.IsDBNull("retry_pending"))
        {
            return null;
        }
        return new IncrementalView(row.GetInt64("fresh_pending"), row.GetInt64("upgrade_pending"),
            row.GetInt64("retry_pending"), Optional<DateTime>(row, "oldest_ready_at"),
            Optional<DateTime>(row, "upgrade_since"), Optional<DateTime>(row, "last_success_at"));
    }

    /// <summary>汇总在各渠道行间共享。即使没有渠道也要保留作业和心跳快照。</summary>
    private static OperationsMetrics ReadSummary(DbDataReader row)
    {
        return new OperationsMetrics(
            Now: row.GetDateTime("sample_time"),
            LastCycleAt: Optional<DateTime>(row, "last_cycle_at"),
            Pending: Optional<long>(row, "pending_count"),
            Failed: row.GetInt64("failed"),
            Queued: row.GetInt64("queued"),
            Paused: row.GetInt64("paused"),
            Retrying: row.GetInt64("retrying"),
            OldestQueuedAt: Optional<DateTime>(row, "oldest_queued_at"),
            Waiting: row.GetInt64("waiting"),
            Unsupported: row.GetInt64("unsupported"),
            Channels: [],
            Faults: row.GetInt64("article_faults"),
            InvalidTasks: [],
            DetailFaults: row.GetInt64("detail_faults"),
            OldestReadyReplay: ReadReadyReplay(row),
            Incremental: ReadIncremental(row));
    }

    /// <summary>最新任务和最近一份采集报告可能来自不同轮次。具名列可避免增减字段导致同类型计数错位。</summary>
    private static ChannelHealth ReadChannel(DbDataReader row, DateTime now, int staleHours)
    {
        var schedule = GetNullableString(row, row.GetOrdinal("active_schedule"));
        return new ChannelHealth(
            ChannelId: row.GetInt64("channel_id"),
            Name: row.GetString("channel_name"),
            // 资源数与受影响详情按到期资源归属，预览关闭时三项都为零。
            RetentionDays: Optional<int>(row, "retention_days"),
            ExpiredSources: row.GetInt64("expired_sources"),
            AffectedDetails: row.GetInt64("affected_details"),
            AffectedArticles: row.GetInt64("affected_articles"),
            // 资源历史和详情产出分别决定尝试、写入和新增的时间基准。
            LastSourceAt: Optional<DateTime>(row, "last_source_at"),
            LastAttemptAt: Optional<DateTime>(row, "last_attempt_at"),
            LastSuccessAt: Optional<DateTime>(row, "last_written_at"),
            LastAddedAt: Optional<DateTime>(row, "last_added_at"),
            Stale: IsStale(schedule, now, row.GetDateTime("write_baseline"), staleHours),
            NoNewData: IsStale(schedule, now, row.GetDateTime("add_baseline"), staleHours),
            // 退避、许可等待、隔离和损坏计数各有判据，不能相加作为待办总数。
            PendingDetails: row.GetInt64("pending_details"),
            OldestPendingAt: Optional<DateTime>(row, "oldest_pending"),
            BlockedDetails: row.GetInt64("blocked_details"),
            RetryingDetails: row.GetInt64("retrying_details"),
            IsolatedDetails: row.GetInt64("isolated_details"),
            InvalidRetryDetails: row.GetInt64("invalid_retry_details"),
            InvalidRetrySourceId: Optional<long>(row, "invalid_id"),
            InvalidFailureCountDetails: row.GetInt64("invalid_failure_count_details"),
            InvalidFailureCountSourceId: Optional<long>(row, "invalid_count_id"),
            // 最近任务可能没有采集报告，最近成功时间也可能来自更早一轮。
            LatestTaskId: Optional<long>(row, "latest_task_id"),
            LatestTaskStatus: GetNullableString(row, row.GetOrdinal("latest_status")),
            LatestTaskError: GetNullableString(row, row.GetOrdinal("latest_error")),
            LatestTaskAt: Optional<DateTime>(row, "latest_task_at"),
            LastSuccessfulRoundAt: Optional<DateTime>(row, "last_success"),
            RepeatedFailure: row.GetBoolean("repeated_failure"),
            InactiveTaskId: Optional<long>(row, "inactive"),
            AbandonedTaskId: Optional<long>(row, "abandoned"),
            // 以下列只读最近一份报告，旧报告缺少的页面进度保留为空。
            ReportTaskId: Optional<long>(row, "report_task_id"),
            Discovered: row.GetInt64("discovered"),
            UniqueLinks: row.GetInt64("unique_links"),
            Listed: row.GetInt64("listed"),
            Added: row.GetInt64("added"),
            Updated: row.GetInt64("updated"),
            Unlisted: row.GetInt64("unlisted"),
            ScanCapped: row.GetBoolean("scan_capped"),
            DiscoveryLimitStreak: row.GetInt64("discovery_limit_streak"),
            CompletedPages: Optional<int>(row, "completed_pages"),
            FailedPage: Optional<int>(row, "failed_page"),
            ListComplete: Optional<bool>(row, "list_complete"),
            ListStopReason: GetNullableString(row, row.GetOrdinal("list_stop_reason")))
        { Active = schedule is not null };
    }
}
