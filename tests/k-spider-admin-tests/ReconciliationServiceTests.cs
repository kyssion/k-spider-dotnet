using KSpider.Grpc.Execution;
using KSpider.Admin.Common.Json;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>重派与放弃策略沿用同一套节点和任务快照。测试类标记只在主文件声明。</summary>
[TestClass]
public sealed partial class ReconciliationServiceTests
{
    [TestMethod]
    public async Task AliveRunningTaskIsNotRedispatched()
    {
        var harness = NewHarness(probeAlive: true);
        harness.Seed("running", failCount: 0);

        await harness.Service.ReconcileStaleTasksAsync(CancellationToken.None);

        Assert.AreEqual(0, harness.Dispatcher.Dispatches.Count);
        Assert.AreEqual("running", harness.Repository.Tasks.Single().Status);
    }

    [TestMethod]
    public async Task DeadRunningTaskIsRedispatched()
    {
        var harness = NewHarness(probeAlive: false);
        harness.Seed("running", failCount: 0);

        await harness.Service.ReconcileStaleTasksAsync(CancellationToken.None);

        Assert.AreEqual(1, harness.Dispatcher.Dispatches.Count);
        Assert.AreEqual("pushed", harness.Repository.Tasks.Single().Status);
        var extra = AdminJson.Deserialize<TaskExtraView>(harness.Repository.Tasks.Single().ExtraJson);
        Assert.AreEqual(1, extra!.FailCount);
    }

    [TestMethod]
    public async Task FailLimitMovesTaskToAbandoned()
    {
        var harness = NewHarness(probeAlive: false);
        harness.Seed("run_failed", failCount: 3);

        await harness.Service.ReconcileStaleTasksAsync(CancellationToken.None);

        Assert.AreEqual(0, harness.Dispatcher.Dispatches.Count);
        Assert.AreEqual("abandoned", harness.Repository.Tasks.Single().Status);
    }

    [TestMethod]
    public async Task DeadRunningTaskAtFailLimitIsAbandoned()
    {
        var harness = NewHarness(probeAlive: false);
        harness.Seed("running", failCount: 3);

        await harness.Service.ReconcileStaleTasksAsync(CancellationToken.None);

        Assert.AreEqual(0, harness.Dispatcher.Dispatches.Count);
        Assert.AreEqual("abandoned", harness.Repository.Tasks.Single().Status);
    }

    [TestMethod]
    public async Task NewTaskWaitsForCapabilityThenRedispatchesOriginalSnapshot()
    {
        var ready = new NodeSnapshot(AliveNodeId, NodeTypes.Crawler, 0, DateTimeOffset.UtcNow,
            new HashSet<string> { "web.json.list", "web.html.detail" }, 1,
            new HashSet<string> { "feed.example.org" });
        var execution = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip",
            new CrawlRule("https://feed.example.org/", "$", "url", "#body"));
        var harness = NewHarness(false, ready with { ExecutionVersion = 0 });
        harness.Seed("run_failed", 1, execution);
        var initial = harness.Repository.Tasks.Single();
        await harness.Service.ReconcileStaleTasksAsync(CancellationToken.None);
        Assert.IsEmpty(harness.Dispatcher.Dispatches);
        Assert.AreEqual(initial, harness.Repository.Tasks.Single());
        harness.Directory.Add(ready);
        await harness.Service.ReconcileStaleTasksAsync(CancellationToken.None);
        Assert.AreEqual(initial.TaskDetailJson, harness.Dispatcher.Dispatches.Single().TaskDetailJson);
        Assert.AreEqual(initial.TaskDetailJson, harness.Repository.Tasks.Single().TaskDetailJson);
        Assert.AreEqual(AliveNodeId, harness.Repository.Tasks.Single().NodeId);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(3)]
    public async Task HostClockAheadCannotPrematurelyRedispatchOrAbandon(int failCount)
    {
        var harness = NewHarness(probeAlive: false);
        harness.Seed("run_failed", failCount);
        var task = harness.Repository.Tasks.Single();
        var written = DateTime.UtcNow.AddDays(-1);
        var fresh = task with { CreateTime = written, UpdateTime = written };
        harness.Repository.Seed(fresh);

        // 测试配置超时为一秒，严格超过窗口才允许处理。
        harness.Repository.DatabaseUtcNow = written.AddSeconds(1);
        await harness.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(fresh, harness.Repository.Tasks.Single());
        Assert.AreEqual(0, harness.Dispatcher.Dispatches.Count);

        harness.Repository.DatabaseUtcNow = written.AddSeconds(2);
        await harness.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(failCount == 3 ? "abandoned" : "pushed", harness.Repository.Tasks.Single().Status);
        Assert.AreEqual(failCount == 3 ? 0 : 1, harness.Dispatcher.Dispatches.Count);
    }

    /// <summary>单节点明确失败可回派，失联和归属不明则保留等待。</summary>
    [TestMethod]
    [DataRow("push_failed", true)]
    [DataRow("run_failed", true)]
    [DataRow("pushing", false)]
    [DataRow("pushed", false)]
    [DataRow("running", false)]
    public async Task OnlyExplicitFailureCanReturnToOriginalNode(string status, bool retried)
    {
        var harness = NewHarness(false, new NodeSnapshot(DeadNodeId, NodeTypes.Crawler, 0, DateTimeOffset.UtcNow));
        harness.Seed(status, 1);
        await harness.Service.ReconcileStaleTasksAsync(default);
        var row = harness.Repository.Tasks.Single();
        Assert.AreEqual(retried ? "pushed" : status, row.Status);
        Assert.AreEqual(retried ? 2 : 1, AdminJson.Deserialize<TaskExtraView>(row.ExtraJson)!.FailCount);
        Assert.AreEqual(retried ? 1 : 0, harness.Dispatcher.Dispatches.Count);
    }

    /// <summary>原节点即使更空闲也不抢占首选。仅已冷却的运行失败且可跳过存量时，保留它作为最后的回填机会。</summary>
    [TestMethod]
    [DataRow("run_failed", "skip", true)]
    [DataRow("run_failed", "overwrite", false)]
    [DataRow("run_failed", "append", false)]
    [DataRow("push_failed", "skip", false)]
    [DataRow("running", "skip", false)]
    public void FallbackRequiresConfirmedFailureAndBackfill(string status, string mode, bool fallback)
    {
        const int version = ChannelExecution.CurrentVersion;
        var execution = new ChannelExecution(version, "stats.zxfb.list", "stats.zxfb.detail", mode, null);
        var next = new NodeSnapshot(AliveNodeId, NodeTypes.Crawler, 1, DateTimeOffset.UtcNow,
            new HashSet<string> { execution.SourceAdapter, execution.DetailAdapter }, version,
            new HashSet<string> { ChannelExecution.StatsHost });
        var h = NewHarness(false, next);
        h.Directory.Add(next with { NodeId = DeadNodeId, RunningTasks = 0 });
        h.Seed(status, 1, execution);
        var task = h.Repository.Tasks.Single();
        var plan = RedispatchPolicy.Evaluate(task, ReconciliationTrigger.Inactive, 3, h.Directory, new NodeSelector())
            as RedispatchPolicy.Retry;
        Assert.IsNotNull(plan);
        Assert.AreEqual(AliveNodeId, plan.Selected.NodeId);
        Assert.AreEqual(AliveNodeId, plan.Candidates.Single().NodeId);
        Assert.AreEqual(fallback ? DeadNodeId : (Guid?)null, plan.Fallback?.NodeId);
    }

    /// <summary>暂停和退役的处置优先于失败上限。节点离线无法证明退役渠道的执行已经结束。</summary>
    [TestMethod]
    [DataRow("paused", "run_failed", 3, "run_failed")]
    [DataRow("paused", "push_failed", 0, "push_failed")]
    [DataRow("retired", "running", 3, "running")]
    [DataRow("retired", "push_failed", 0, "abandoned")]
    [DataRow("retired", "run_failed", 0, "abandoned")]
    public async Task ChannelStateTakesPrecedenceOnNodeLoss(string channel, string status, int failures, string expected)
    {
        var h = NewHarness(false);
        h.Seed(status, failures);
        var original = h.Repository.Tasks.Single() with { ChannelStatus = channel };
        h.Repository.Seed(original);
        h.Guard.TryAcquire(7, original.Id);
        await h.Service.RequeueNodeTasksAsync(DeadNodeId, default);
        var result = h.Repository.Tasks.Single();
        Assert.AreEqual(expected, result.Status);
        Assert.AreEqual(original.ExtraJson, result.ExtraJson);
        Assert.AreEqual(expected != "abandoned", h.Guard.IsHeld(7));
        Assert.IsEmpty(h.Dispatcher.Dispatches);
        Assert.IsEmpty(h.Dispatcher.Cancels);
    }
}
