using KSpider.Grpc.Execution;
using KSpider.Admin.Common.Json;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>扫描必须越过阻塞行与坏数据，跨页、回绕和时钟回拨都要服从数据库时间。</summary>
public sealed partial class ReconciliationServiceTests
{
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
}
