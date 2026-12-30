using KSpider.Grpc.Execution;
using KSpider.Admin.Common.Json;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class ReconciliationServiceTests
{
    private static readonly Guid DeadNodeId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid AliveNodeId = Guid.Parse("33333333-3333-3333-3333-333333333333");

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

    /// <summary>十条无法处理的同时间任务也必须让出扫描位置，下一轮仍能回到早先跳过的任务。</summary>
    [TestMethod]
    public async Task FullPageOfBlockedTasksDoesNotStarveLaterTasks()
    {
        var harness = NewHarness(false);
        var execution = ChannelExecution.FromChannel("stats.zxfb.list", "stats.zxfb.detail", "skip", "{}");
        harness.Seed("run_failed", 0, execution);
        var first = harness.Repository.Tasks.Single();
        // 倒序写入，所有记录使用同一微秒，防止游标退化为仅比较时间。
        for (var id = 11; id > 1; id--)
        {
            harness.Repository.Seed(first with
            {
                Id = id,
                TaskDetailJson = AdminJson.Serialize(new TaskDetail(id + 10, RoundTypes.List, 1,
                    Execution: id == 11 ? null : execution)),
            });
        }
        await harness.Service.ReconcileStaleTasksAsync(default);
        Assert.IsEmpty(harness.Dispatcher.Dispatches);
        await harness.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(11L, harness.Dispatcher.Dispatches.Single().TaskId);
        Assert.AreEqual(first, harness.Repository.Tasks.Single(t => t.Id == first.Id));

        harness.Directory.Add(new NodeSnapshot(AliveNodeId, NodeTypes.Crawler, 0, DateTimeOffset.UtcNow,
            new HashSet<string> { "stats.zxfb.list", "stats.zxfb.detail" }, 1,
            new HashSet<string> { ChannelExecution.StatsHost }));
        await harness.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(11, harness.Dispatcher.Dispatches.Select(request => request.TaskId).Distinct().Count());
    }

    /// <summary>恰好整页时重扫不空耗节拍。数据库回拨时刚写入的失败必须重新等待冷却。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExactPageWrapsAndRespectsClockRollback(bool rollback)
    {
        var harness = NewHarness(false);
        harness.Seed("run_failed", 0);
        var first = harness.Repository.Tasks.Single();
        harness.Repository.DatabaseUtcNow = first.UpdateTime.AddSeconds(2);
        for (var id = 1; id <= 10; id++)
        {
            harness.Repository.Seed(first with { Id = id, TaskDetailJson = "{}" });
        }
        await harness.Service.ReconcileStaleTasksAsync(default);
        Assert.IsEmpty(harness.Dispatcher.Dispatches);
        harness.Repository.Seed(first);
        if (rollback)
        {
            harness.Repository.DatabaseUtcNow = first.UpdateTime.AddSeconds(1);
            await harness.Service.ReconcileStaleTasksAsync(default);
            Assert.IsEmpty(harness.Dispatcher.Dispatches);
            harness.Repository.DatabaseUtcNow = first.UpdateTime.AddSeconds(2);
        }
        await harness.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(first.Id, harness.Dispatcher.Dispatches.Single().TaskId);
    }

    /// <summary>损坏快照不能重派，唯有可核实且到期的旧代次才允许释放。</summary>
    [TestMethod]
    [DataRow(true, 30, "abandoned")]
    [DataRow(true, 29, "running")]
    [DataRow(false, 60, "running")]
    public async Task BrokenExecutionRequiresDeadlineAndIdentity(bool token, int seconds, string expected)
    {
        var h = NewHarness(false);
        h.Seed("running", 0);
        var task = h.Repository.Tasks.Single();
        h.Repository.DatabaseUtcNow = task.CreateTime.AddSeconds(seconds);
        h.Repository.Seed(task with
        {
            TaskDetailJson = """{"channel_id":7,"round_type":"list","batch_limit":1,"execution":null,"max_runtime_seconds":30}""",
            ExtraJson = token ? task.ExtraJson : "{}",
        });
        await h.Guard.RestoreFromTasksAsync(h.Repository, default);
        Assert.IsTrue(h.Guard.IsHeld(7));
        await h.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(expected == "running", h.Guard.IsHeld(7));
        Assert.AreEqual(expected, h.Repository.Tasks.Single().Status);
        Assert.IsEmpty(h.Dispatcher.Dispatches);
    }

    /// <summary>反序列化整包失败仍要恢复互斥，只有期限本身也可信才允许到期释放。</summary>
    [TestMethod]
    [DataRow("30", true)]
    [DataRow("null", false)]
    [DataRow("-1", false)]
    [DataRow("604801", false)]
    public async Task MalformedBatchRetainsOwnershipUntilVerifiedExpiry(string deadline, bool released)
    {
        var h = NewHarness(false);
        h.Seed("running", 0);
        var task = h.Repository.Tasks.Single();
        h.Repository.DatabaseUtcNow = task.CreateTime.AddDays(2);
        h.Repository.Seed(task with
        {
            TaskDetailJson = $$"""{"channel_id":7,"round_type":"list","batch_limit":{},"max_runtime_seconds":{{deadline}}}""",
        });
        await h.Guard.RestoreFromTasksAsync(h.Repository, default);
        Assert.IsTrue(h.Guard.IsHeld(7));
        await h.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(released ? "abandoned" : "running", h.Repository.Tasks.Single().Status);
        Assert.AreEqual(!released, h.Guard.IsHeld(7));
        Assert.IsEmpty(h.Dispatcher.Dispatches);
    }

    /// <summary>执行参数正常也不能替代派发代次，否则可能把未知归属的任务重新下发。</summary>
    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"dispatch_token\":\" \"}")]
    [DataRow("{\"dispatch_token\":42}")]
    public async Task MissingIdentityCannotRedispatch(string json)
    {
        var h = NewHarness(false);
        h.Seed("run_failed", 0);
        var row = h.Repository.Tasks.Single() with { ExtraJson = json };
        h.Repository.Seed(row);
        await h.Service.RequeueNodeTasksAsync(row.NodeId, default);
        await h.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(row, h.Repository.Tasks.Single());
        Assert.IsEmpty(h.Dispatcher.Dispatches);
    }

    /// <summary>单行脏数据不能阻断同一页的其他渠道。</summary>
    [TestMethod]
    public async Task InvalidFailureCountDoesNotBlockFollowingRows()
    {
        var harness = NewHarness(false);
        harness.Seed("run_failed", 0);
        var good = harness.Repository.Tasks.Single();
        harness.Repository.Seed(good with { ExtraJson = """{"fail_count":"bad"}""" });
        harness.Repository.Seed(good with { Id = 2 });
        await harness.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(2L, harness.Dispatcher.Dispatches.Single().TaskId);
        Assert.AreEqual("run_failed", harness.Repository.Tasks.Single(t => t.Id == 1).Status);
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

    /// <summary>只要还有兼容节点，暂时满载不能把连续否认变为放弃，也不能占用新的重试次数。</summary>
    [TestMethod]
    public async Task ConfirmedDenialWaitsForCompatibleCapacity()
    {
        var probe = new DenialProbe { Second = () => new ProbeResult(false, true) };
        var h = NewHarness(false, new NodeSnapshot(AliveNodeId, NodeTypes.Crawler, SchedulerOptions.DefaultCapacity,
            DateTimeOffset.UtcNow), probe);
        h.Seed("running", 1);
        var original = h.Repository.Tasks.Single();
        h.Guard.TryAcquire(7, original.Id);
        await h.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual(2, probe.Calls);
        Assert.AreEqual(original, h.Repository.Tasks.Single());
        Assert.IsTrue(h.Guard.IsHeld(7));
        Assert.IsEmpty(h.Dispatcher.Dispatches);
        Assert.IsEmpty(h.Dispatcher.Cancels);
    }

    /// <summary>用闸门证明并发上界，整页慢探测之间只等待一次窗口，取消时释放全部等待者。</summary>
    [TestMethod]
    public async Task BoundedProbePageDoesNotStarveNextPage()
    {
        var probe = new BarrierProbe();
        var h = NewHarness(false, probeOverride: probe);
        h.Seed("pushed", 0);
        var first = h.Repository.Tasks.Single();
        for (var i = 2; i <= 11; i++)
        {
            h.Repository.Seed(first with
            {
                Id = i,
                Status = i == 11 ? "run_failed" : "pushed",
                TaskDetailJson = AdminJson.Serialize(new TaskDetail(20 + i, RoundTypes.List, 1))
            });
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var scan = h.Service.ReconcileStaleTasksAsync(stop.Token);
        await probe.Full.Task.WaitAsync(stop.Token);
        Assert.AreEqual(8, probe.Active);
        probe.Release.SetResult();
        await scan;
        Assert.AreEqual(10, probe.Total);
        Assert.AreEqual(0, probe.Active);
        await h.Service.ReconcileStaleTasksAsync(stop.Token);
        Assert.AreEqual(11L, h.Dispatcher.Dispatches.Single().TaskId);

        probe = new BarrierProbe();
        h = NewHarness(false, probeOverride: probe);
        h.Seed("running", 0);
        scan = h.Service.ReconcileStaleTasksAsync(stop.Token);
        await probe.Started.Task.WaitAsync(stop.Token);
        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => scan);
        Assert.AreEqual(0, probe.Active);
        Assert.IsEmpty(h.Dispatcher.Dispatches);
    }

    private sealed class BarrierProbe : IProbeService
    {
        internal readonly TaskCompletionSource Full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Active;
        internal int Total;

        public async Task<ProbeResult> ProbeAsync(Guid nodeId, long taskId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Total);
            if (Interlocked.Increment(ref Active) == 8)
            {
                Full.TrySetResult();
            }
            Started.TrySetResult();
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
                if (taskId == 1)
                {
                    throw new IOException("模拟单条探测异常");
                }
                return new ProbeResult(true);
            }
            finally
            {
                Interlocked.Decrement(ref Active);
            }
        }
    }

    /// <summary>无需接手节点时，仅连续否认可以提前终结。旧代次即使延迟应答也不能跨过条件更新。</summary>
    [TestMethod]
    [DataRow("pushed", false, false)]
    [DataRow("pushed", true, false)]
    [DataRow("pushing", true, false)]
    [DataRow("running", true, false)]
    [DataRow("pushed", true, true)]
    public async Task RepeatedDenialReleasesOnlyObservedOwner(string status, bool denied, bool newer)
    {
        var probe = new DenialProbe();
        var h = NewHarness(false, new NodeSnapshot(DeadNodeId, NodeTypes.Crawler, 0, DateTimeOffset.UtcNow), probe);
        h.Seed(status, 0);
        var old = h.Repository.Tasks.Single();
        h.Guard.TryAcquire(7, old.Id);
        probe.Second = () =>
        {
            if (newer)
            {
                h.Repository.Seed(old with { ExtraJson = """{"dispatch_token":"new","fail_count":0}""" });
            }
            return new ProbeResult(false, denied);
        };
        await h.Service.ReconcileStaleTasksAsync(default);
        var abandoned = denied && !newer;
        Assert.AreEqual(2, probe.Calls);
        Assert.AreEqual(abandoned ? "abandoned" : status, h.Repository.Tasks.Single().Status);
        Assert.AreEqual(!abandoned, h.Guard.IsHeld(7));
        Assert.AreEqual(abandoned ? 1 : 0, h.Dispatcher.Cancels.Count);
        Assert.IsEmpty(h.Dispatcher.Dispatches);
    }

    private sealed class DenialProbe : IProbeService
    {
        internal int Calls;
        internal Func<ProbeResult> Second { get; set; } = () => default;
        public Task<ProbeResult> ProbeAsync(Guid nodeId, long taskId, CancellationToken cancellationToken) =>
            Task.FromResult(++Calls == 1 ? new ProbeResult(false, true) : Second());
    }

    /// <summary>即使有最近进度、探测仍存活，整轮时限也不随重派刷新。</summary>
    [TestMethod]
    public async Task DeadlineIncludesFreshProgress()
    {
        var h = NewHarness(true);
        h.Seed("running", 0);
        var row = h.Repository.Tasks.Single();
        var now = row.CreateTime.AddSeconds(30);
        h.Repository.Seed(row with
        {
            UpdateTime = now,
            TaskDetailJson =
            AdminJson.Serialize(new TaskDetail(7, RoundTypes.List, 100, MaxRuntimeSeconds: 30))
        });
        h.Repository.DatabaseUtcNow = now.AddMilliseconds(-1);
        await h.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual("running", h.Repository.Tasks.Single().Status);
        h.Repository.DatabaseUtcNow = now;
        await h.Service.ReconcileStaleTasksAsync(default);
        Assert.AreEqual("abandoned", h.Repository.Tasks.Single().Status);
        Assert.AreEqual(1, h.Dispatcher.Cancels.Count);
        Assert.IsEmpty(h.Dispatcher.Dispatches);
    }

    private static Harness NewHarness(bool probeAlive, NodeSnapshot? node = null, IProbeService? probeOverride = null)
    {
        var repository = new FakeTaskRepository();
        var dispatcher = new FakeNodeDispatcher();
        var guard = new ChannelRoundGuard(NullLogger<ChannelRoundGuard>.Instance);
        var adminTasks = new AdminTaskService(
            repository,
            dispatcher,
            [guard],
            NullLogger<AdminTaskService>.Instance);
        var probe = probeOverride ?? new FakeProbeService { Alive = probeAlive };
        var directory = new FakeNodeDirectory();
        directory.Add(node ?? new NodeSnapshot(AliveNodeId, NodeTypes.Crawler, 0, DateTimeOffset.UtcNow));
        var options = Options.Create(new ReconciliationOptions
        {
            InactivityTimeoutSeconds = 1,
            ProbeTimeoutSeconds = 1,
            ProbeAttempts = 1,
            ProbeWindowSeconds = 1,
            MaxFailCount = 3,
            ScanBatchSize = 10,
        });
        var service = new ReconciliationService(
            repository,
            adminTasks,
            probe,
            directory,
            dispatcher,
            guard,
            new NodeSelector(),
            options,
            TimeProvider.System,
            NullLogger<ReconciliationService>.Instance);
        return new Harness(service, repository, dispatcher, directory, guard);
    }

    private sealed class Harness
    {
        public Harness(
            ReconciliationService service,
            FakeTaskRepository repository,
            FakeNodeDispatcher dispatcher, FakeNodeDirectory directory, ChannelRoundGuard guard)
        {
            Guard = guard;
            Directory = directory;
            Service = service;
            Repository = repository;
            Dispatcher = dispatcher;
        }

        public ReconciliationService Service { get; }

        public FakeTaskRepository Repository { get; }

        public FakeNodeDispatcher Dispatcher { get; }

        public FakeNodeDirectory Directory { get; }
        public ChannelRoundGuard Guard { get; }

        public void Seed(string status, int failCount, ChannelExecution? execution = null)
        {
            Repository.Seed(new SysTaskRecord(
                1,
                DeadNodeId,
                TaskTypes.ChannelRound,
                AdminJson.Serialize(new TaskDetail(7, RoundTypes.List, 100, Execution: execution)),
                status,
                AdminJson.Serialize(new { dispatch_token = "token-1", fail_count = failCount }),
                DateTime.UtcNow.AddMinutes(-10),
                DateTime.UtcNow.AddMinutes(-10)));
        }
    }
}
