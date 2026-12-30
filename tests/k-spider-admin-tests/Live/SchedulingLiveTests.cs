using KSpider.Admin.Hosting;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>允许取消预读，阻塞条件更新。重派先提交时通知最新持有者，节点先成功时不能再发取消。</summary>
    [TestMethod]
    [DataRow("pushing")]
    [DataRow("success")]
    public Task CancellationTargetsOnlyTheCommittedDispatch(string concurrentStatus)
    {
        var dispatcher = new FakeNodeDispatcher();
        return WithConsoleAsync(async (_, db, services, ct) =>
        {
            var service = services.GetRequiredService<IAdminTaskService>();
            var guard = services.GetRequiredService<ChannelRoundGuard>();
            await using var sql = new NpgsqlCommand("""
                INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
                VALUES(gen_random_uuid(),'channel_round','{"channel_id":7,"round_type":"list","batch_limit":10}',
                       'running','{"dispatch_token":"original","fail_count":0}')
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsTrue(guard.TryAcquire(7, 1));
            var replacement = Guid.NewGuid();
            await using var block = await db.BeginTransactionAsync(ct);
            sql.CommandText = "LOCK TABLE sys_task IN EXCLUSIVE MODE";
            await sql.ExecuteNonQueryAsync(ct);
            var cancel = service.TryCancelAsync(1, "人工取消", ct);
            sql.CommandText = "SELECT EXISTS(SELECT FROM pg_locks WHERE relation='sys_task'::regclass AND NOT granted)";
            while (!cancel.IsCompleted && !(bool)(await sql.ExecuteScalarAsync(ct))!)
            {
                await Task.Delay(10, ct);
            }
            Assert.IsFalse(cancel.IsCompleted);
            Assert.IsEmpty(dispatcher.Cancels);
            sql.CommandText = concurrentStatus == "success"
                ? "UPDATE sys_task SET status='success' WHERE id=1"
                : """
                    UPDATE sys_task SET status='pushing',node_id=@node,update_time=clock_timestamp(),
                        extra='{"dispatch_token":"replacement","fail_count":1}' WHERE id=1
                    """;
            sql.Parameters.AddWithValue("node", replacement);
            await sql.ExecuteNonQueryAsync(ct);
            await block.CommitAsync(ct);
            var result = await cancel;
            var stored = await service.GetAsync(1, ct);
            Assert.IsNotNull(stored);
            if (concurrentStatus == "success")
            {
                Assert.AreEqual(TaskTransitionOutcome.Conflict, result.Outcome);
                Assert.AreEqual("success", stored.Status);
                Assert.IsEmpty(dispatcher.Cancels);
                Assert.IsTrue(guard.IsHeld(7));
                return;
            }

            Assert.IsTrue(result.Applied);
            Assert.AreEqual("cancelled", stored.Status);
            Assert.AreEqual(stored, result.Task);
            Assert.AreEqual(replacement, stored.NodeId);
            Assert.IsFalse(guard.IsHeld(7));
            Assert.IsTrue((await service.TryCancelAsync(1, "再次取消", ct)).Applied);
            Assert.AreEqual(replacement, dispatcher.CancelNodes.Single());
            Assert.AreEqual(1L, dispatcher.Cancels.Single().TaskId);
            Assert.AreEqual("replacement", dispatcher.Cancels.Single().DispatchToken.Value);
        }, services => services.AddSingleton<INodeDispatcher>(dispatcher));
    }

    /// <summary>让两个重试都通过预检再放行。客户端在换代前后取消的边界和失败方的互斥归属同时可见。</summary>
    [TestMethod]
    [DataRow("unchanged", RetryOutcome.Dispatched, RetryOutcome.Conflict, true)]
    [DataRow("paused", RetryOutcome.Inactive, RetryOutcome.Inactive, true)]
    [DataRow("cancelled", RetryOutcome.Conflict, RetryOutcome.Conflict, false)]
    [DataRow("removed", RetryOutcome.NotFound, RetryOutcome.NotFound, false)]
    public Task ConcurrentManualRetriesRespectGuardOwnership(string change, RetryOutcome first, RetryOutcome second, bool held)
    {
        var nodes = new FakeNodeDirectory();
        var nodeId = Guid.NewGuid();
        nodes.Add(new NodeSnapshot(nodeId, "crawler", 0, DateTimeOffset.UtcNow));
        var dispatcher = new FakeNodeDispatcher();
        return WithConsoleAsync(async (_, db, services, ct) =>
        {
            var retry = services.GetRequiredService<TaskRetryService>();
            var guard = services.GetRequiredService<ChannelRoundGuard>();
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('重试','retry');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'采集','a','b');
                INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
                VALUES(gen_random_uuid(),'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1}',
                       'run_failed','{"dispatch_token":"old","fail_count":3}');
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            await Assert.ThrowsAsync<OperationCanceledException>(() => retry.RetryAsync(1, new CancellationToken(true)));
            Assert.IsFalse(guard.IsHeld(1));

            var outcomes = await CompeteForRetryAsync(db, retry, dispatcher, change, ct);
            CollectionAssert.AreEquivalent(new[] { first, second }, outcomes);
            Assert.AreEqual(held, guard.IsHeld(1));
            if (first != RetryOutcome.Dispatched)
            {
                Assert.IsEmpty(dispatcher.Dispatches);
                return;
            }
            var sent = dispatcher.Dispatches.Single();
            Assert.AreNotEqual("old", sent.DispatchToken.Value);
            Assert.IsTrue(guard.TryGetActiveTaskId(1, out var owner));
            Assert.AreEqual(1L, owner);
            Assert.IsFalse(guard.TryAcquire(1, 2));
            sql.CommandText = """
                SELECT count(*)=1 AND bool_and(id=1 AND status='pushed' AND node_id=@node
                    AND extra->>'dispatch_token'=@token AND extra->>'fail_count'='3')
                    AND NOT EXISTS(SELECT FROM sys_channel_schedule) FROM sys_task
                """;
            sql.Parameters.AddWithValue("node", nodeId);
            sql.Parameters.AddWithValue("token", sent.DispatchToken.Value);
            Assert.AreEqual(true, await sql.ExecuteScalarAsync(ct));
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(nodes);
            services.AddSingleton<INodeDispatcher>(dispatcher);
        });
    }

    /// <summary>普通 SELECT 仍可读，两个 FOR UPDATE 都排队后再模拟并发变化，不靠定时延迟猜测竞争时点。</summary>
    private static async Task<RetryOutcome[]> CompeteForRetryAsync(
        NpgsqlConnection db, TaskRetryService retry, FakeNodeDispatcher dispatcher, string change, CancellationToken ct)
    {
        await using var block = await db.BeginTransactionAsync(ct);
        await using var sql = new NpgsqlCommand("LOCK TABLE channel IN EXCLUSIVE MODE", db);
        await sql.ExecuteNonQueryAsync(ct);
        using var browser = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var attempts = Task.WhenAll(retry.RetryAsync(1, browser.Token), retry.RetryAsync(1, browser.Token));
        sql.CommandText = "SELECT count(*) FROM pg_locks WHERE relation='channel'::regclass AND NOT granted";
        while (!attempts.IsCompleted && (long)(await sql.ExecuteScalarAsync(ct))! < 2)
        {
            await Task.Delay(10, ct);
        }
        Assert.IsFalse(attempts.IsCompleted);
        Assert.IsEmpty(dispatcher.Dispatches);
        await browser.CancelAsync();
        if (change != "unchanged")
        {
            sql.CommandText = change switch
            {
                "paused" => "UPDATE channel SET status='paused' WHERE id=1",
                "cancelled" => "UPDATE sys_task SET status='cancelled' WHERE id=1",
                "removed" => "UPDATE sys_task SET status='cancelled' WHERE id=1; DELETE FROM sys_task WHERE id=1",
                _ => throw new ArgumentOutOfRangeException(nameof(change)),
            };
            await sql.ExecuteNonQueryAsync(ct);
        }
        await block.CommitAsync(ct);
        return await attempts;
    }

    /// <summary>回填历史可重复执行，清理后进度仍在，版本冲突不推进。</summary>
    [TestMethod]
    public Task ScheduleProgressSurvivesHistoryCleanup() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var store = services.GetRequiredService<ITaskRepository>();
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('调度','调度');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'频道','a','b');
            INSERT INTO sys_task(node_id,task_type,task_detail,status,create_time)
            VALUES(gen_random_uuid(),'channel_round','{"channel_id":1}','success','2026-01-01 09:00+00')
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var baseline = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "002_sys_tables.sql"), ct);
        await using var upgrade = new NpgsqlCommand(baseline, db);
        await upgrade.ExecuteNonQueryAsync(ct);
        var cutoff = (await store.GetDatabaseUtcNowAsync(ct)).AddDays(1);
        Assert.AreEqual(1, await store.DeleteTerminalOlderThanAsync(cutoff, 10, ct));
        Assert.AreEqual(new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc), (await store.GetLastRunTimesAsync(ct))[1]);
        // 月初只触发一次，历史在第八天清空也不能让重启后的第十二天重复补跑。
        var cache = new ChannelRuntimeCache();
        cache.Reset(await store.GetLastRunTimesAsync(ct));
        var monthly = ChannelSchedule.Parse("""{"enabled":true,"cron":"0 9 1 * *","timezone":"UTC"}""");
        var evaluator = new ChannelScheduleEvaluator();
        var start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        Assert.IsFalse(evaluator.IsDue(monthly, start.AddDays(11), cache.GetLastRun(1), start.AddDays(-1)));
        Assert.IsTrue(evaluator.IsDue(monthly, start.AddMonths(1), cache.GetLastRun(1), start.AddDays(-1)));
        var input = new SysTaskInsert(Guid.NewGuid(), "channel_round", """{"channel_id":1}""", "success", "{}", 1);
        var task = await store.InsertAsync(input, ct);
        await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.ChannelUnavailableException>(() =>
            store.InsertAsync(input with { RequiredChannelUpdateTime = cutoff }, ct));
        Assert.AreEqual(1, await store.DeleteTerminalOlderThanAsync(cutoff, 10, ct));
        await upgrade.ExecuteNonQueryAsync(ct);
        Assert.AreEqual(task.CreateTime, (await store.GetLastRunTimesAsync(ct))[1]);
    });

    /// <summary>核对空渠道、已建单和终结后的持久化进度与持有者。</summary>
    [TestMethod]
    public Task UncertainRoundReadsProgressAndOwner() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var setup = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'样例','s','d');
            """, db);
        await setup.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<ITaskRepository>();
        var empty = await store.RecoverRoundAsync(1, ct);
        Assert.IsNull(empty.LastRunAt);
        Assert.IsNull(empty.ActiveId);
        var task = await store.InsertAsync(new SysTaskInsert(Guid.NewGuid(), "channel_round",
            """{"channel_id":1}""", "pushing", "{}", 1), ct);
        var held = await store.RecoverRoundAsync(1, ct);
        Assert.AreEqual(task.CreateTime, held.LastRunAt);
        Assert.AreEqual(task.Id, held.ActiveId);
        Assert.IsTrue(await store.TryCancelAsync(task.Id, "测试释放", ct));
        var released = await store.RecoverRoundAsync(1, ct);
        Assert.IsNull(released.ActiveId);
        Assert.AreEqual(task.CreateTime, released.LastRunAt);
    });

    /// <summary>两个独立管理端共享同一库，节点下行用已有测试替身接收。</summary>
    [TestMethod]
    public Task OverlappingAdminsRespectTaskAndProgress() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        WebApplication BuildIndependentAdmin()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration["Database:ConnectionString"] = db.ConnectionString;
            builder.Services.AddAdminServices(builder.Configuration);
            builder.Services.RemoveAll<IHostedService>();
            var nodes = new TestSupport.FakeNodeDirectory();
            nodes.Add(new NodeSnapshot(Guid.NewGuid(), "crawler", 0, DateTimeOffset.UtcNow,
                new HashSet<string> { "stats.zxfb.list", "stats.zxfb.detail" }, 1,
                new HashSet<string> { "www.stats.gov.cn" }));
            builder.Services.AddSingleton<INodeDirectory>(nodes);
            builder.Services.AddSingleton<INodeDispatcher>(new TestSupport.FakeNodeDispatcher());
            return builder.Build();
        }
        await using var a = BuildIndependentAdmin();
        await using var b = BuildIndependentAdmin();
        var left = a.Services.GetRequiredService<SchedulerLoop>();
        var right = b.Services.GetRequiredService<SchedulerLoop>();
        // 第三个管理端只在任务结束后参与竞争，排除非终态检查和竞争后缓存刷新的影响。
        await using var delayed = BuildIndependentAdmin();
        var stale = delayed.Services.GetRequiredService<SchedulerLoop>();
        await Task.WhenAll(left.ScanAsync(ct), right.ScanAsync(ct), stale.ScanAsync(ct));
        await using var command = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('调度','guard');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule)
            VALUES (1,'调度','stats.zxfb.list','stats.zxfb.detail','{"enabled":true,"interval_seconds":600}');
            """, db);
        await command.ExecuteNonQueryAsync(ct);
        command.CommandText = "SELECT count(*) FROM sys_task WHERE task_detail->>'channel_id'='1'";
        await left.ScanAsync(ct);
        await left.ScanAsync(ct);
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));
        await right.ScanAsync(ct);
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));

        // 任务快速完成后仍要保护同一周期，不能只看非终态映射。
        async Task FinishAsync()
        {
            await using var finish = new NpgsqlCommand("UPDATE sys_task SET status='success' WHERE status='pushed'", db);
            await finish.ExecuteNonQueryAsync(ct);
        }
        await FinishAsync();
        await stale.ScanAsync(ct);
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));
        await right.ScanAsync(ct);
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));
        var manual = await right.RunChannelAsync(1, ct);
        Assert.IsNotNull(manual.TaskId);
        Assert.IsNull((await left.RunChannelAsync(1, ct)).TaskId);
        await FinishAsync();
        await left.ScanAsync(ct);
        Assert.AreEqual(2L, await command.ExecuteScalarAsync(ct));
        // 两个管理端对已到期的日历计划并发建单，锁后的新快照只能放行一次。
        // 选取 UTC 两小时前的整点，避免测试跨分或跨日时恰好进入下一次调度。
        await using var reset = new NpgsqlCommand("""
            UPDATE sys_task SET create_time=now()-interval '4 hours';
            UPDATE sys_channel_schedule SET last_run_at=now()-interval '4 hours';
            UPDATE channel SET schedule=jsonb_build_object('enabled',true,'timezone','UTC',
                'cron',to_char((now()-interval '2 hours') AT TIME ZONE 'UTC','"0 "FMHH24" * * *"')),
                update_time=now()-interval '4 hours';
            """, db);
        await reset.ExecuteNonQueryAsync(ct);
        await using var c = BuildIndependentAdmin();
        await using var d = BuildIndependentAdmin();
        await Task.WhenAll(c.Services.GetRequiredService<SchedulerLoop>().ScanAsync(ct),
            d.Services.GetRequiredService<SchedulerLoop>().ScanAsync(ct));
        Assert.AreEqual(3L, await command.ExecuteScalarAsync(ct));
        command.CommandText = "SELECT count(*) FROM sys_task WHERE status='pushed'";
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));
    });
}
