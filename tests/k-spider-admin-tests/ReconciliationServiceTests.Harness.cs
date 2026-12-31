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

namespace KSpider.Admin.Tests;

/// <summary>只有节点编号是固定样本，每次建例都重新创建仓储、目录、互斥和探测依赖。</summary>
public sealed partial class ReconciliationServiceTests
{
    private static readonly Guid DeadNodeId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid AliveNodeId = Guid.Parse("33333333-3333-3333-3333-333333333333");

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
