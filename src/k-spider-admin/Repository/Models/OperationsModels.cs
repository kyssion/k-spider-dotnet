namespace KSpider.Admin.Repository.Models;

/// <summary>列表不取大字段，只有详情会填充正文。</summary>
internal sealed record ArticleView(long Id, long DetailId, long SourceId, long ChannelId, string ChannelName,
    string? Title, string SourceUrl, string Status, int FailCount, string? LastError, DateTime? NextRetryAt,
    DateTime UpdatedAt, string? Body, string InputState);

/// <summary>作业完成只表示区间已扫描，解析结果按累计计数查看。</summary>
internal sealed record ArticleJobView(long Id, string Kind, string Status, long? FromId, long? ToId,
    long LastId, long Succeeded, long Failed, DateTime UpdatedAt, DateTime CreatedAt, long? Skipped,
    int StorageFailures, string? LastError, DateTime? NextAttemptAt, long? StorageDetailId);

/// <summary>渠道数据新鲜度与到期影响，所有指标均为只读。</summary>
internal sealed record ChannelHealth(long ChannelId, string Name, DateTime? LastSourceAt, int? RetentionDays,
    long ExpiredSources, long AffectedDetails, long AffectedArticles, bool Stale, bool RepeatedFailure,
    DateTime? LastAttemptAt, DateTime? LastSuccessAt, DateTime? LastAddedAt, long? InactiveTaskId,
    long? AbandonedTaskId, DateTime? LastSuccessfulRoundAt);

/// <summary>加工心跳缺失时待办数为空，不能把未知显示为零。</summary>
internal sealed record OperationsView(int OnlineNodes, long? Pending, DateTime? LastCycleAt, long FailedArticles,
    long QueuedJobs, IReadOnlyList<ChannelHealth> Channels, IReadOnlyList<string> Alerts,
    long PausedJobs, long RetryingJobs, DateTime? OldestQueuedAt, long WaitingArticles, long UnsupportedDetails);
