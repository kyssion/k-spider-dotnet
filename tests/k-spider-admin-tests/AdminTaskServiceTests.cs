using System.Text.Json;
using KSpider.Admin.Common.Json;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class AdminTaskServiceTests
{
    private static readonly Guid NodeId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [TestMethod]
    public async Task CreateForDispatchStoresPushingWithToken()
    {
        var (service, repository, _, _) = NewService();
        var task = await service.CreateForDispatchAsync(NewPlan(), NodeId, CancellationToken.None);

        Assert.AreEqual("pushing", task.Status);
        Assert.AreEqual(NodeId, task.NodeId);
        var extra = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson);
        Assert.IsNotNull(extra);
        Assert.IsFalse(string.IsNullOrWhiteSpace(extra.DispatchToken));
        Assert.AreEqual(0, extra.FailCount);
        Assert.AreEqual(1, repository.Tasks.Count);
    }

    [TestMethod]
    public async Task MarkPushedRequiresCurrentToken()
    {
        var (service, _, _, _) = NewService();
        var task = await service.CreateForDispatchAsync(NewPlan(), NodeId, CancellationToken.None);
        var token = TokenOf(task);

        var applied = await service.MarkPushedAsync(task.Id, token, CancellationToken.None);
        Assert.IsTrue(applied.Applied);

        var stale = await service.MarkPushedAsync(
            task.Id,
            DispatchToken.From("stale-token"),
            CancellationToken.None);
        Assert.AreEqual(TaskTransitionOutcome.Conflict, stale.Outcome);
    }

    /// <summary>离线也要校验传给仓储的原因，防止序列化器把截断的半个字符悄悄改成替换字符。</summary>
    [TestMethod]
    public async Task PushFailurePreservesCompleteCharactersAndDispatchIdentity()
    {
        var (service, repository, _, _) = NewService();
        var task = await service.CreateForDispatchAsync(NewPlan(), NodeId, CancellationToken.None);
        var token = TokenOf(task);
        var prefix = "节点\0离线".PadRight(1999, 'a');

        var result = await service.MarkPushFailedAsync(task.Id, token, prefix + "🌐", CancellationToken.None);

        Assert.IsTrue(result.Applied);
        var stored = repository.Tasks.Single();
        Assert.AreEqual("push_failed", stored.Status);
        var extra = AdminJson.Deserialize<TaskExtraView>(stored.ExtraJson);
        Assert.IsNotNull(extra);
        Assert.AreEqual("节点\uFFFD离线".PadRight(1999, 'a'), extra.LastError);
        Assert.AreEqual(token.Value, extra.DispatchToken);
        Assert.AreEqual(0, extra.FailCount);
    }

    [TestMethod]
    public async Task CancelUpdatesStateNotifiesObserverAndSendsFastPath()
    {
        var (service, _, dispatcher, observer) = NewService();
        var task = await service.CreateForDispatchAsync(NewPlan(), NodeId, CancellationToken.None);

        var result = await service.TryCancelAsync(task.Id, "manual", CancellationToken.None);

        Assert.IsTrue(result.Applied);
        Assert.AreEqual("cancelled", (await service.GetAsync(task.Id, CancellationToken.None))!.Status);
        Assert.AreEqual(1, dispatcher.Cancels.Count);
        Assert.AreEqual(1, observer.Notifications.Count);
        Assert.AreEqual(task.Id, observer.Notifications[0].TaskId);
        Assert.AreEqual(NewPlan().ChannelId, observer.Notifications[0].ChannelId);
    }

    /// <summary>提交后的通知复核独立于请求。读库失败不能暗示调用方重发，也不能把取消发给旧节点。</summary>
    [TestMethod]
    public async Task CancelKeepsCommittedResultWhenNotificationReadFails()
    {
        var (service, repository, dispatcher, observer) = NewService();
        var task = await SeedTaskAsync(repository, "running", 0);
        using var request = new CancellationTokenSource();
        CancellationToken? followUp = null;
        repository.OnRead = (row, ct) =>
        {
            if (row?.Status == "cancelled")
            {
                followUp = ct;
                throw new KDbException("取消后读库失败", new IOException());
            }
        };

        var result = await service.TryCancelAsync(task.Id, "人工取消", request.Token);

        Assert.IsTrue(result.Applied);
        Assert.AreEqual("cancelled", repository.Tasks.Single().Status);
        Assert.IsNull(result.Task);
        Assert.AreEqual(CancellationToken.None, followUp);
        Assert.IsEmpty(dispatcher.Cancels);
        Assert.AreEqual(task.Id, observer.Notifications.Single().TaskId);
    }

    [TestMethod]
    public async Task RedispatchStopsAtFailLimit()
    {
        var (service, repository, _, _) = NewService();
        var task = await SeedTaskAsync(repository, "run_failed", failCount: 3);

        var result = await service.TryRedispatchAsync(
            task,
            NodeId,
            3,
            CancellationToken.None);

        Assert.AreEqual(TaskTransitionOutcome.FailLimitReached, result.Outcome);
        Assert.AreEqual("run_failed", repository.Tasks.Single().Status);
    }

    [TestMethod]
    public async Task RedispatchFromRunningRotatesToken()
    {
        var (service, repository, _, _) = NewService();
        // running 任务只由对账在探测确认节点不可达后重派；extra 携带未知键验证 admin 不覆盖节点维护的键。
        var task = await SeedTaskAsync(
            repository,
            "running",
            failCount: 1,
            extraJson: """{"dispatch_token":"token-1","fail_count":1,"test_keep":"node-value"}""");

        var result = await service.TryRedispatchAsync(
            task,
            NodeId,
            3,
            CancellationToken.None);

        Assert.IsTrue(result.Applied);
        Assert.IsNotNull(result.Token);
        var updated = repository.Tasks.Single();
        Assert.AreEqual("pushing", updated.Status);
        var extra = AdminJson.Deserialize<TaskExtraView>(updated.ExtraJson);
        Assert.AreEqual(2, extra!.FailCount);
        Assert.AreEqual(result.Token.Value.Value, extra.DispatchToken);
        using var document = JsonDocument.Parse(updated.ExtraJson);
        Assert.AreEqual("node-value", document.RootElement.GetProperty("test_keep").GetString());
    }

    [TestMethod]
    public async Task RedispatchFromTerminalIsInvalid()
    {
        var (service, repository, _, _) = NewService();
        var task = await SeedTaskAsync(repository, "success", failCount: 0);

        var result = await service.TryRedispatchAsync(
            task,
            NodeId,
            3,
            CancellationToken.None);

        Assert.AreEqual(TaskTransitionOutcome.InvalidTransition, result.Outcome);
        Assert.AreEqual("success", repository.Tasks.Single().Status);
    }

    [TestMethod]
    public async Task AbandonRunningTaskApplies()
    {
        var (service, repository, _, observer) = NewService();
        var task = await SeedTaskAsync(repository, "running", failCount: 3);

        var result = await service.TryAbandonAsync(task, "fail limit", CancellationToken.None);

        Assert.IsTrue(result.Applied);
        Assert.AreEqual("abandoned", repository.Tasks.Single().Status);
        Assert.AreEqual(1, observer.Notifications.Count);
    }

    [TestMethod]
    public async Task ObserveTerminalNodeResultNotifiesObserverWithoutWritingStatus()
    {
        var (service, repository, _, observer) = NewService();
        var task = await SeedTaskAsync(repository, "success", failCount: 0);

        var result = await service.ObserveNodeResultAsync(
            task.Id,
            TokenOf(task),
            AdminTaskStatus.Success,
            CancellationToken.None);

        Assert.IsTrue(result.Applied);
        Assert.AreEqual("success", repository.Tasks.Single().Status);
        Assert.AreEqual(1, observer.Notifications.Count);
    }

    [TestMethod]
    public async Task FailedResultKeepsGuardAndBecomesStaleAfterManualRetry()
    {
        var (service, repository, _, observer) = NewService();
        var task = await SeedTaskAsync(repository, "run_failed", failCount: 1);
        var token = TokenOf(task);
        var observed = await service.ObserveNodeResultAsync(task.Id, token, AdminTaskStatus.RunFailed, default);
        Assert.IsTrue(observed.Applied);
        Assert.AreEqual(task, repository.Tasks.Single());

        var retry = await service.TryManualRetryAsync(task, NodeId, default);
        Assert.IsTrue(retry.Applied);
        var stale = await service.ObserveNodeResultAsync(task.Id, token, AdminTaskStatus.RunFailed, default);
        Assert.AreEqual(TaskTransitionOutcome.Conflict, stale.Outcome);
        Assert.AreEqual("pushing", repository.Tasks.Single().Status);
        Assert.AreEqual(0, observer.Notifications.Count);
    }

    [TestMethod]
    public async Task ObserveNonTerminalNodeResultIsConflict()
    {
        var (service, repository, _, observer) = NewService();
        var task = await SeedTaskAsync(repository, "running", failCount: 0);

        var result = await service.ObserveNodeResultAsync(
            task.Id,
            TokenOf(task),
            AdminTaskStatus.Success,
            CancellationToken.None);

        Assert.AreEqual(TaskTransitionOutcome.Conflict, result.Outcome);
        Assert.AreEqual(0, observer.Notifications.Count);
    }

    private static TaskPlan NewPlan()
    {
        return new TaskPlan(
            7,
            TaskTypes.ChannelRound,
            new TaskDetail(7, RoundTypes.List, 100));
    }

    private static DispatchToken TokenOf(SysTaskRecord task)
    {
        var extra = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson);
        Assert.IsNotNull(extra?.DispatchToken);
        return DispatchToken.From(extra.DispatchToken);
    }

    private static async Task<SysTaskRecord> SeedTaskAsync(
        FakeTaskRepository repository,
        string status,
        int failCount,
        string? extraJson = null)
    {
        var record = new SysTaskRecord(
            100,
            NodeId,
            TaskTypes.ChannelRound,
            AdminJson.Serialize(new TaskDetail(7, RoundTypes.List, 100)),
            status,
            extraJson ?? AdminJson.Serialize(new { dispatch_token = "token-1", fail_count = failCount }),
            DateTime.UtcNow.AddMinutes(-5),
            DateTime.UtcNow.AddMinutes(-5));
        repository.Seed(record);
        await Task.CompletedTask;
        return record;
    }

    private static (AdminTaskService Service, FakeTaskRepository Repository, FakeNodeDispatcher Dispatcher,
        RecordingTerminalObserver Observer) NewService()
    {
        var repository = new FakeTaskRepository();
        var dispatcher = new FakeNodeDispatcher();
        var observer = new RecordingTerminalObserver();
        var service = new AdminTaskService(
            repository,
            dispatcher,
            [observer],
            NullLogger<AdminTaskService>.Instance);
        return (service, repository, dispatcher, observer);
    }
}
