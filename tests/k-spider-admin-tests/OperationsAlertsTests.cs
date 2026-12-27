using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>以固定数据库时钟验证告警边界，不依赖后台调度周期或本机时区。</summary>
[TestClass]
public sealed class OperationsAlertsTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly PostgresOperationsRepository.Metrics Healthy = new(
        Now, LastCycleAt: Now, Pending: 0, Failed: 0, Queued: 0, Paused: 0, Retrying: 0,
        OldestQueuedAt: null, Waiting: 0, Unsupported: 0, Channels: [], Faults: 0,
        InvalidTasks: [], DetailFaults: 0, OldestReadyReplay: null, Incremental: null);

    private static void AssertKeys(IReadOnlyList<MonitorAlert> alerts, params string[] expected) =>
        CollectionAssert.AreEqual(expected, alerts.Select(a => a.Key).ToArray());

    /// <summary>恰好到时的心跳和重放仍正常，积压年龄与数量达到阈值时已经需要告警。</summary>
    [TestMethod]
    public void BacklogAndTimeoutHaveDifferentBoundaries()
    {
        var limits = new MonitoringOptions { ProcessTimeoutSeconds = 30, ArticleBacklogHours = 2, BacklogThreshold = 7 };
        var cutoff = Now.AddSeconds(-30);
        var snapshot = Healthy with
        {
            LastCycleAt = cutoff,
            Pending = 7,
            Queued = 1,
            OldestQueuedAt = cutoff,
            OldestReadyReplay = new ReadyReplayView(91, 17, null, cutoff),
            Incremental = new IncrementalView(7, 0, 0, Now.AddHours(-2), null, Now),
        };

        var alerts = OperationsAlerts.Evaluate(snapshot, 1, limits, new());
        AssertKeys(alerts, "article-age", "backlog");

        var later = OperationsAlerts.Evaluate(snapshot with { Now = Now.AddTicks(1) }, 1, limits, new());
        AssertKeys(later, "article-age", "heartbeat", "backlog", "queued", "stalled:91");
        Assert.AreEqual(91L, later[^1].JobId);
        Assert.AreEqual("critical", later.Single(a => a.Code == "heartbeat").Severity);
    }

    /// <summary>普通冷却与过期许可需要不同操作，键和级别必须一起改变。</summary>
    [TestMethod]
    public void HostReviewChangesIdentityAndSeverity()
    {
        var wait = new HostWaitView("example.org", Now.AddMinutes(1), null, null, null);
        var cooling = OperationsAlerts.Evaluate(Healthy with { HostWaits = [wait] }, 1, new(), new()).Single();
        var expired = wait with { CooldownUntil = null, LeaseUntil = Now, ReviewId = Guid.NewGuid() };
        var review = OperationsAlerts.Evaluate(Healthy with { HostWaits = [expired] }, 1, new(), new()).Single();

        Assert.AreEqual("host:example.org:False", cooling.Key);
        Assert.AreEqual("warning", cooling.Severity);
        Assert.AreEqual("host:example.org:True", review.Key);
        Assert.AreEqual("critical", review.Severity);
        Assert.AreEqual("host", review.Code);
        Assert.AreEqual(wait.Host, review.Host);
    }

    /// <summary>触顶与未保存可同时出现，陈旧与静默、连续失败与单次放弃则各只显示一项。</summary>
    [TestMethod]
    public void ChannelRulesKeepIndependentSignalsAndReportLinks()
    {
        var channel = new ChannelHealth(12, "测试", LastSourceAt: null, RetentionDays: null,
            ExpiredSources: 0, AffectedDetails: 0, AffectedArticles: 0, Stale: true, RepeatedFailure: true,
            LastAttemptAt: null, LastSuccessAt: null, LastAddedAt: null, InactiveTaskId: null,
            AbandonedTaskId: 42, LastSuccessfulRoundAt: null, PendingDetails: 1, BlockedDetails: 0,
            NoNewData: true, ReportTaskId: 40, Discovered: 10000, UniqueLinks: 10000, Listed: 9999,
            Added: 9999, Updated: 0, Unlisted: 1, ScanCapped: true, DiscoveryLimitStreak: 0,
            OldestPendingAt: Now.AddHours(-3), CompletedPages: 1, FailedPage: null, ListComplete: true,
            ListStopReason: null, LatestTaskId: 42, LatestTaskStatus: "abandoned", LatestTaskError: null,
            LatestTaskAt: Now, RetryingDetails: 0, IsolatedDetails: 0, InvalidRetryDetails: 1,
            InvalidRetrySourceId: 88, InvalidFailureCountDetails: 0, InvalidFailureCountSourceId: null)
        { Active = true };
        var runtime = new ChannelRuntimeCache();
        runtime.RecordWait(12, "节点满载");
        var limits = new MonitoringOptions { DetailBacklogHours = 3 };
        var alerts = OperationsAlerts.Evaluate(Healthy with { Channels = [channel] }, 1, limits, runtime);

        AssertKeys(alerts, "schedule:12", "age:12", "stale:12", "unlisted:12", "scan:12", "retry:12", "repeat:12");
        Assert.AreEqual("渠道 12 定时任务到期未建单，节点满载", alerts[0].Message);
        Assert.IsTrue(alerts.All(a => a.ChannelId == 12));
        Assert.AreEqual(40L, alerts.Single(a => a.Code == "unlisted").TaskIds!.Single());
        Assert.AreEqual(40L, alerts.Single(a => a.Code == "scan").TaskIds!.Single());
        Assert.AreEqual(88L, alerts.Single(a => a.Code == "retry").SourceId);
        Assert.AreEqual("critical", alerts[^1].Severity);
    }
}
