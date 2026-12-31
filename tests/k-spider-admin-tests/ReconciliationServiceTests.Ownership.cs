using KSpider.Admin.Common.Json;
using KSpider.Admin.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>核实派发身份和执行时限，避免在归属不明时重派或释放互斥。</summary>
public sealed partial class ReconciliationServiceTests
{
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
}
