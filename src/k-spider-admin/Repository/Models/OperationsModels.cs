namespace KSpider.Admin.Repository.Models;

/// <summary>列表不取大字段，只有详情会填充正文。</summary>
internal sealed record ArticleView(long Id, long DetailId, long SourceId, long ChannelId, string ChannelName,
    string? Title, string SourceUrl, string Status, int FailCount, string? LastError, DateTime? NextRetryAt,
    DateTime UpdatedAt, string? Body, string InputState);

/// <summary>作业完成只表示区间已扫描，解析结果按累计计数查看。</summary>
internal sealed record ArticleJobView(long Id, string Kind, string Status, long? FromId, long? ToId,
    long LastId, long Succeeded, long Failed, DateTime UpdatedAt, DateTime CreatedAt, long? Skipped,
    int StorageFailures, string? LastError, DateTime? NextAttemptAt, long? StorageDetailId, DateTime? LastProgressAt);

/// <summary>仅跟踪可执行的排队重放。等待起点可晚于游标推进时间，退避中的作业不占位。</summary>
internal sealed record ReadyReplayView(long Id, long LastId, DateTime? LastProgressAt, DateTime ReadySince);

/// <summary>渠道数据新鲜度与到期影响，所有指标均为只读。</summary>
internal sealed record ChannelHealth(long ChannelId, string Name, DateTime? LastSourceAt, int? RetentionDays,
    long ExpiredSources, long AffectedDetails, long AffectedArticles, bool Stale, bool RepeatedFailure,
    DateTime? LastAttemptAt, DateTime? LastSuccessAt, DateTime? LastAddedAt, long? InactiveTaskId,
    long? AbandonedTaskId, DateTime? LastSuccessfulRoundAt,
    long PendingDetails, long BlockedDetails, bool NoNewData, long? ReportTaskId, long Discovered, long UniqueLinks,
    long Listed, long Added, long Updated,
    long Unlisted, bool ScanCapped, long DiscoveryLimitStreak, DateTime? OldestPendingAt,
    int? CompletedPages, int? FailedPage, bool? ListComplete, string? ListStopReason,
    long? LatestTaskId, string? LatestTaskStatus, string? LatestTaskError, DateTime? LatestTaskAt,
    long RetryingDetails, long IsolatedDetails, long InvalidRetryDetails, long? InvalidRetrySourceId,
    long InvalidFailureCountDetails, long? InvalidFailureCountSourceId)
{
    // 仅用于判断是否巡检，不向旧客户端增加新的调度状态口径。
    internal bool Active { get; init; }
}

/// <summary>只有核对条件满足才提供恢复编号，采集许可始终留在数据库内。</summary>
internal sealed record HostWaitView(string Host, DateTime? CooldownUntil, string? Reason, DateTime? LeaseUntil, Guid? ReviewId);

/// <summary>恢复编号仅对当前资源输入有效，不暴露原始字节和地址。</summary>
internal sealed record DetailFaultView(long Id, long SourceId, long ChannelId, int Attempts, string LastError,
    DateTime? NextAttemptAt, DateTime UpdatedAt);

/// <summary>只暴露当前输入的存储故障，恢复请求按隔离编号而非可复用的详情号提交。</summary>
internal sealed record ArticleFaultView(long Id, long DetailId, long ChannelId, int Attempts, string LastError,
    DateTime? NextAttemptAt, DateTime InputTime);

/// <summary>同一已提交周期的三类可执行量。旧心跳整体缺失，不能把未知冒充已清空。</summary>
internal sealed record IncrementalView(long FreshPending, long UpgradePending, long RetryPending,
    DateTime? OldestReadyAt, DateTime? UpgradeSince, DateTime? LastSuccessAt);

/// <summary>加工心跳缺失时待办数为空，不能把未知显示为零。</summary>
internal sealed record OperationsView(int OnlineNodes, long? Pending, DateTime? LastCycleAt, long FailedArticles,
    long QueuedJobs, IReadOnlyList<ChannelHealth> Channels, IReadOnlyList<string> Alerts,
    long PausedJobs, long RetryingJobs, DateTime? OldestQueuedAt, long WaitingArticles, long UnsupportedDetails, long IncrementalFaults, long DetailFaults,
    IReadOnlyList<HostWaitView> HostWaits, ReadyReplayView? OldestReadyReplay, IncrementalView? Incremental = null)
{
    // 仅供后台巡检识别状态变化，HTTP 仍然返回原有字符串列表。
    internal IReadOnlyDictionary<string, string> AlertStates { get; init; } = new Dictionary<string, string>();
}
