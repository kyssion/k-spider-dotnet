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

    private static Harness NewHarness(bool probeAlive, NodeSnapshot? node = null)
    {
        var repository = new FakeTaskRepository();
        var dispatcher = new FakeNodeDispatcher();
        var observer = new RecordingTerminalObserver();
        var adminTasks = new AdminTaskService(
            repository,
            dispatcher,
            [observer],
            NullLogger<AdminTaskService>.Instance);
        var probe = new FakeProbeService { Alive = probeAlive };
        var directory = new FakeNodeDirectory();
        directory.Add(node ?? new NodeSnapshot(AliveNodeId, NodeTypes.Crawler, 0, DateTimeOffset.UtcNow));
        var guard = new ChannelRoundGuard(NullLogger<ChannelRoundGuard>.Instance);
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
        return new Harness(service, repository, dispatcher, directory);
    }

    private sealed class Harness
    {
        public Harness(
            ReconciliationService service,
            FakeTaskRepository repository,
            FakeNodeDispatcher dispatcher, FakeNodeDirectory directory)
        {
            Directory = directory;
            Service = service;
            Repository = repository;
            Dispatcher = dispatcher;
        }

        public ReconciliationService Service { get; }

        public FakeTaskRepository Repository { get; }

        public FakeNodeDispatcher Dispatcher { get; }

        public FakeNodeDirectory Directory { get; }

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
