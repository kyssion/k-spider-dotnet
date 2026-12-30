using System.Net;
using System.Text.Json;
using Grpc.Core;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tests.TestSupport;
using KSpider.Grpc.Execution;
using KSpider.Grpc.Scheduler;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>走完整 HTTP 管道和真实下行派发器，只替换数据库和节点流。</summary>
[TestClass]
public sealed class TaskRetryApiTests
{
    private const string Retry = "/api/tasks/1/retry";

    /// <summary>条件更新未命中时只看复读结果。失败状态也可能属于新的派发，不能凭状态名放掉互斥。</summary>
    [TestMethod]
    [DataRow(null, RetryOutcome.NotFound, true)]
    [DataRow("cancelled", RetryOutcome.Conflict, true)]
    [DataRow("abandoned", RetryOutcome.Conflict, true)]
    [DataRow("success", RetryOutcome.Conflict, true)]
    [DataRow("pushing", RetryOutcome.Conflict, false)]
    [DataRow("running", RetryOutcome.Conflict, false)]
    [DataRow("push_failed", RetryOutcome.Conflict, false)]
    [DataRow("run_failed", RetryOutcome.Conflict, false)]
    [DataRow("unknown", RetryOutcome.Conflict, false)]
    public void RetryMissReleasesOnlyConfirmedTerminalOrMissingTask(string? status, RetryOutcome expected, bool release)
    {
        var task = new SysTaskRecord(1, Guid.NewGuid(), TaskTypes.ChannelRound, "{}", "run_failed",
            """{"dispatch_token":"old"}""", default, default);
        var observed = status is null
            ? new TaskTransitionResult(TaskTransitionOutcome.NotFound)
            : new TaskTransitionResult(TaskTransitionOutcome.Conflict,
                task with { Status = status, ExtraJson = """{"dispatch_token":"new"}""" });
        var decision = RetryMiss.Decide(task, observed);
        Assert.AreEqual(expected, decision.Outcome);
        Assert.AreEqual(release, decision.ReleaseGuard);
    }

    /// <summary>只在原记录完全没变时才复核渠道。缺失复读证据时既不能报满载，也不能判定任务消失。</summary>
    [TestMethod]
    public void OnlyUnchangedConflictNeedsChannelReview()
    {
        var task = new SysTaskRecord(1, Guid.NewGuid(), TaskTypes.ChannelRound, "{}", "push_failed", "{}", default, default);
        Assert.AreEqual(new RetryMiss(RetryOutcome.Busy, false),
            RetryMiss.Decide(task, new TaskTransitionResult(TaskTransitionOutcome.Conflict, task)));
        Assert.AreEqual(new RetryMiss(RetryOutcome.Conflict, false),
            RetryMiss.Decide(task, new TaskTransitionResult(TaskTransitionOutcome.Conflict)));
        Assert.AreEqual(new RetryMiss(RetryOutcome.Conflict, false),
            RetryMiss.Decide(task, new TaskTransitionResult(TaskTransitionOutcome.InvalidTransition, task)));
    }

    [TestMethod]
    [DataRow("push_failed")]
    [DataRow("run_failed")]
    public async Task RetryReusesOriginalSnapshotAndAllowsOnlyNode(string status)
    {
        await using var app = await AdminApiHarness.StartAsync();
        var original = Seed(app, status);
        var writer = new Writer();
        using var node = app.Registry.Register(original.NodeId, "crawler", null, writer,
            ["stats.zxfb.list", "stats.zxfb.detail"], 1, [ChannelExecution.StatsHost]);

        using var response = await app.PostJsonAsync(Retry);
        Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
        var sent = writer.Messages.Single().TaskDispatch;
        Assert.AreEqual("1", sent.TaskId);
        Assert.AreEqual(original.TaskDetailJson, sent.TaskDetailJson);
        Assert.AreNotEqual("old", sent.DispatchToken);
        Assert.IsFalse(string.IsNullOrWhiteSpace(sent.DispatchToken));
        var current = (await app.Tasks.FindNonTerminalAsync(default)).Single();
        Assert.AreEqual("pushed", current.Status);
        Assert.AreEqual(original.NodeId, current.NodeId);
        Assert.AreEqual(original.CreateTime, current.CreateTime);
        using var extra = JsonDocument.Parse(current.ExtraJson);
        Assert.AreEqual(sent.DispatchToken, extra.RootElement.GetProperty("dispatch_token").GetString());
        Assert.AreEqual(3, extra.RootElement.GetProperty("fail_count").GetInt32());
        Assert.IsTrue(extra.RootElement.GetProperty("retained").GetBoolean());
        Assert.IsFalse(extra.RootElement.TryGetProperty("last_error", out _));
        Assert.IsFalse(await app.Tasks.TryRedispatchAsync(original, Guid.NewGuid(), "late", default));
        Assert.IsFalse(await app.Tasks.TryAbandonAsync(original, "过期扫描", default));
    }

    /// <summary>模拟节点先于推送回写更新任务。只能承认本次派发的执行进展，不能覆盖取消或其他代次。</summary>
    [TestMethod]
    [DataRow("running", true, HttpStatusCode.NoContent)]
    [DataRow("success", true, HttpStatusCode.NoContent)]
    [DataRow("run_failed", true, HttpStatusCode.NoContent)]
    [DataRow("cancelled", true, HttpStatusCode.Conflict)]
    [DataRow("running", false, HttpStatusCode.Conflict)]
    public async Task PushReceiptRecognizesOnlyCurrentAttempt(string status, bool sameAttempt, HttpStatusCode expected)
    {
        await using var app = await AdminApiHarness.StartAsync();
        var task = Seed(app);
        var writer = new Writer
        {
            OnWrite = () =>
            {
                var pushing = app.Tasks.Tasks.Single();
                Assert.AreEqual("pushing", pushing.Status);
                app.Tasks.Seed(pushing with
                {
                    Status = status,
                    ExtraJson = sameAttempt ? pushing.ExtraJson : """{"dispatch_token":"replacement","fail_count":3}""",
                });
            },
        };
        using var node = app.Registry.Register(task.NodeId, "crawler", null, writer,
            ["stats.zxfb.list", "stats.zxfb.detail"], 1, [ChannelExecution.StatsHost]);
        using var response = await app.PostJsonAsync(Retry);
        Assert.AreEqual(expected, response.StatusCode);
        var current = app.Tasks.Tasks.Single();
        Assert.AreEqual(status, current.Status);
        var sent = writer.Messages.Single().TaskDispatch.DispatchToken;
        Assert.AreEqual(sameAttempt ? sent : "replacement", TaskDetail.ReadDispatchIdentity(current.ExtraJson)?.DispatchToken);
    }

    [TestMethod]
    public async Task RejectsMissingNonFailedAndUnsupportedTasks()
    {
        await using var app = await AdminApiHarness.StartAsync();
        using var missing = await app.PostJsonAsync(Retry);
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
        var original = Seed(app);
        foreach (var state in new[] { "pushing", "pushed", "running", "success", "abandoned", "cancelled", "unknown" })
        {
            await ExpectConflictAsync(app, original with { Status = state }, "只有推送失败或运行失败");
        }
        await ExpectConflictAsync(app, original with { TaskType = "other" }, "任务类型");
        await ExpectConflictAsync(app, original with { ExtraJson = "{}" }, "执行配置无效");
        foreach (var json in new[]
        {
            "{}",
            """{"channel_id":7,"round_type":"detail","batch_limit":1}""",
            """{"channel_id":7,"round_type":"list","batch_limit":1,"execution":null}""",
            """{"channel_id":7,"round_type":"list","batch_limit":1,"execution":{"version":999}}""",
        })
        {
            await ExpectConflictAsync(app, original with { TaskDetailJson = json }, "执行配置无效");
        }
    }

    [TestMethod]
    public async Task RejectsInactiveBusyOrUnmatchedChannelBeforeDispatch()
    {
        await using var app = await AdminApiHarness.StartAsync();
        foreach (var status in new[] { "paused", "retired" })
        {
            await ExpectConflictAsync(app, Seed(app, channelStatus: status), "渠道未启用");
        }
        var original = Seed(app);
        var writer = new Writer();
        await ExpectConflictAsync(app, original, "没有匹配");
        using var wrongHost = app.Registry.Register(Guid.NewGuid(), "crawler", null, writer,
            ["stats.zxfb.list", "stats.zxfb.detail"], 1, ["example.org"]);
        await ExpectConflictAsync(app, original, "没有匹配");
        using var node = app.Registry.Register(Guid.NewGuid(), "crawler", null, writer,
            ["stats.zxfb.list", "stats.zxfb.detail"], 1, [ChannelExecution.StatsHost]);
        app.Tasks.Seed(original with { Id = 2, Status = "running" });
        await ExpectConflictAsync(app, original, "该渠道已有其他任务");
        Assert.AreEqual(0, writer.Messages.Count);
    }

    [TestMethod]
    public async Task FailedSendCanBeRetriedForLegacyTask()
    {
        await using var app = await AdminApiHarness.StartAsync();
        var task = Seed(app) with { TaskDetailJson = """{"channel_id":7,"round_type":"list","batch_limit":1}""" };
        app.Tasks.Seed(task);
        var writer = new Writer { Fail = true };
        using var node = app.Registry.Register(task.NodeId, "crawler", null, writer);
        using var failure = await app.PostJsonAsync(Retry);
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
        using var error = await AdminApiHarness.ReadJsonAsync(failure);
        Assert.AreEqual("dispatch_failed", error.RootElement.GetProperty("error").GetString());
        var failed = await app.Tasks.GetAsync(task.Id, default);
        Assert.IsNotNull(failed);
        Assert.AreEqual("push_failed", failed.Status);
        using var extra = JsonDocument.Parse(failed.ExtraJson);
        Assert.AreEqual("手动重试推送失败", extra.RootElement.GetProperty("last_error").GetString());
        writer.Fail = false;
        using var success = await app.PostJsonAsync(Retry);
        Assert.AreEqual(HttpStatusCode.NoContent, success.StatusCode);
        Assert.AreEqual(2, writer.Messages.Count);
        Assert.AreNotEqual(writer.Messages[0].TaskDispatch.DispatchToken, writer.Messages[1].TaskDispatch.DispatchToken);
    }

    private static async Task ExpectConflictAsync(AdminApiHarness app, SysTaskRecord task, string message)
    {
        app.Tasks.Seed(task);
        using var response = await app.PostJsonAsync(Retry);
        Assert.AreEqual(HttpStatusCode.Conflict, response.StatusCode);
        using var error = await AdminApiHarness.ReadJsonAsync(response);
        Assert.Contains(message, error.RootElement.GetProperty("message").GetString()!);
        Assert.AreEqual(task, await app.Tasks.GetAsync(task.Id, default));
    }

    /// <summary>定时未配置也可以立即采集，同渠道并发请求只有一个能建单。</summary>
    [TestMethod]
    public async Task ManualRoundUsesSharedGuardAndCompatibleNode()
    {
        await using var app = await AdminApiHarness.StartAsync();
        const string path = "/api/channels/7/run";
        using var missing = await app.PostJsonAsync(path);
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
        var now = DateTime.UtcNow;
        var channel = new ChannelRecord(7, 1, "采集", "stats.zxfb.list", "stats.zxfb.detail", "skip",
            null, "{}", "active", "{}", now, now);
        app.Channels.Seed(channel);
        using var unavailable = await app.PostJsonAsync(path);
        Assert.IsNull(app.Runtime.GetLastRun(7));
        Assert.AreEqual(HttpStatusCode.Conflict, unavailable.StatusCode);
        Assert.IsEmpty(app.Tasks.Tasks);
        var writer = new Writer();
        using var node = app.Registry.Register(Guid.NewGuid(), "crawler", null, writer,
            ["stats.zxfb.list", "stats.zxfb.detail"], 1, [ChannelExecution.StatsHost]);
        app.Channels.Seed(channel with { Status = "paused" });
        using var paused = await app.PostJsonAsync(path);
        Assert.AreEqual(HttpStatusCode.Conflict, paused.StatusCode);
        Assert.IsNull(app.Runtime.GetLastRun(7));
        app.Channels.Seed(channel);
        var results = await Task.WhenAll(app.PostJsonAsync(path), app.PostJsonAsync(path));
        using var success = results.Single(r => r.StatusCode == HttpStatusCode.Accepted);
        using var blocked = results.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        using var json = await AdminApiHarness.ReadJsonAsync(success);
        Assert.AreEqual(app.Tasks.Tasks.Single().Id, json.RootElement.GetProperty("taskId").GetInt64());
        Assert.AreEqual(1, writer.Messages.Count);
        // 释放互斥后，下一轮仍须等满间隔。调度重启恢复的时间必须和进程内一致。
        var task = app.Tasks.Tasks.Single();
        app.Tasks.Seed(task with { Status = "success" });
        var started = new DateTimeOffset(task.CreateTime);
        var last = app.Runtime.GetLastRun(7);
        Assert.AreEqual(started, last);
        var evaluator = new ChannelScheduleEvaluator();
        var interval = new ChannelSchedule(true, 60);
        Assert.IsFalse(evaluator.IsDue(interval, started.AddSeconds(59), last));
        Assert.IsTrue(evaluator.IsDue(interval, started.AddSeconds(60), last));
        Assert.AreEqual(1, await app.Tasks.DeleteTerminalOlderThanAsync(task.UpdateTime.AddDays(8), 1, default));
        Assert.AreEqual(started.UtcDateTime, (await app.Tasks.GetLastRunTimesAsync(default))[7]);
    }

    /// <summary>首渠道持续失败时其余渠道只派发一次，提交应答丢失后手动也不能绕过互斥。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BrokenChannelDoesNotBlockOrDuplicateOtherRounds(bool committed)
    {
        await using var app = await AdminApiHarness.StartAsync();
        var now = DateTime.UtcNow;
        for (var i = 1; i <= 3; i++)
        {
            app.Channels.Seed(new ChannelRecord(i, 1, $"采集{i}", "stats.zxfb.list", "stats.zxfb.detail", "skip",
                null, """{"enabled":true,"interval_seconds":3600}""", "active", "{}", now, now));
        }
        var writer = new Writer();
        using var node = app.Registry.Register(Guid.NewGuid(), "crawler", null, writer,
            ["stats.zxfb.list", "stats.zxfb.detail"], 1, [ChannelExecution.StatsHost]);
        var errors = 0;
        app.Tasks.OnInsert = (channel, after) =>
        {
            if (channel == 1 && after == committed)
            {
                errors++;
                throw new KDbException("单行写入出错", new InvalidOperationException());
            }
        };
        await app.Scheduler.ScanAsync(default);
        await app.Scheduler.ScanAsync(default);
        Assert.AreEqual(committed ? 1 : 2, errors);
        Assert.AreEqual(committed, app.Runtime.GetLastRun(1).HasValue);
        Assert.AreEqual(committed ? 3 : 2, app.Tasks.Tasks.Count);
        CollectionAssert.AreEquivalent(new long[] { 2, 3 }, writer.Messages.Select(m =>
            TaskDetail.ReadForDispatch(m.TaskDispatch.TaskDetailJson)!.ChannelId).ToArray());
        if (committed)
        {
            using var duplicate = await app.PostJsonAsync("/api/channels/1/run");
            Assert.AreEqual(HttpStatusCode.Conflict, duplicate.StatusCode);
            Assert.AreEqual(1, errors);
        }

        // 全局连接异常只尝试一次，取消后也不能继续扫描。
        app.Tasks.DatabaseUtcNow = now.AddDays(1);
        foreach (var row in app.Tasks.Tasks.ToArray())
        {
            app.Tasks.Seed(row with { Status = "success" });
        }
        var calls = 0;
        app.Tasks.OnInsert = (_, _) =>
        {
            calls++;
            throw new KDbException("数据库不可用", new Npgsql.NpgsqlException("连接断开"));
        };
        await Assert.ThrowsExactlyAsync<KDbException>(() => app.Scheduler.ScanAsync(default));
        Assert.AreEqual(1, calls);
        await Assert.ThrowsAsync<OperationCanceledException>(() => app.Scheduler.ScanAsync(new CancellationToken(true)));
        Assert.AreEqual(1, calls);
    }

    private static SysTaskRecord Seed(AdminApiHarness app, string status = "run_failed", string channelStatus = "active")
    {
        // 当前配置已变更，选点与任务包必须使用建单时的统计局快照。
        var now = DateTime.UtcNow;
        app.Channels.Seed(new ChannelRecord(7, 1, "测试", "changed.list", "changed.detail", "overwrite", null,
            "{}", channelStatus, "{}", now, now));
        var execution = ChannelExecution.FromChannel("stats.zxfb.list", "stats.zxfb.detail", "skip", "{}");
        var plan = new TaskPlan(7, TaskTypes.ChannelRound, new TaskDetail(7, RoundTypes.List, 3, Execution: execution));
        var record = new SysTaskRecord(1, Guid.NewGuid(), plan.TaskType, plan.DetailJson(), status,
            """{"dispatch_token":"old","last_error":"bad","fail_count":3,"retained":true}""", now, now);
        app.Tasks.Seed(record);
        return record;
    }

    private sealed class Writer : IServerStreamWriter<AdminMessage>
    {
        public WriteOptions? WriteOptions { get; set; }
        public List<AdminMessage> Messages { get; } = [];
        public bool Fail { get; set; }
        public Action? OnWrite { get; init; }

        public Task WriteAsync(AdminMessage message) => WriteAsync(message, default);

        public Task WriteAsync(AdminMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            OnWrite?.Invoke();
            return Fail ? throw new IOException("模拟流中断") : Task.CompletedTask;
        }
    }
}
