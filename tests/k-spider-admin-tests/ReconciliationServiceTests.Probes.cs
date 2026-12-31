using KSpider.Admin.Common.Json;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>探测替身与使用它们的场景放在一起，分别控制并发窗口与连续否认的时序。</summary>
public sealed partial class ReconciliationServiceTests
{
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
}
