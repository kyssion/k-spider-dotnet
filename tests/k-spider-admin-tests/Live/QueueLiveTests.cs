using System.Net.Http.Json;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>后来的成功心跳和其他作业的推进，不能覆盖无进度作业。退避截止后才开始累计本次等待。</summary>
    [TestMethod]
    public Task ReadyReplayAndBrokenRetryAreVisible() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('历史','history');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','a','b');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,exec_status,extra)
            VALUES (1,'a','a','b','a','failed','{"next_retry_at":"2026-13-88T12:30:00Z"}'),
                   (1,'b','a','b','b','failed','{"next_retry_at":null}'),
                   (1,'c','a','b','c','failed','{}'),
                   (1,'d','a','b','d','failed',jsonb_build_object('next_retry_at',now()+interval '1 hour'));
            INSERT INTO sys_article_job(kind,status,from_id,to_id,last_id,create_time,last_progress_at,next_attempt_at)
            VALUES ('replay','queued',1,7,0,now()-interval '1 day',NULL,now()+interval '1 hour'),
                   ('replay','queued',1,7,2,now()-interval '1 hour',now()-interval '2 minutes',NULL),
                   ('replay','queued',1,7,3,now()-interval '2 hours',now(),NULL),
                   ('replay','paused',1,7,0,now()-interval '2 days',NULL,NULL);
            INSERT INTO sys_article_job(kind,status,pending_count) VALUES ('incremental','completed',0);
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(view);
        var channel = view.Channels.Single();
        Assert.AreEqual(2L, channel.InvalidRetryDetails);
        Assert.AreEqual(1L, channel.InvalidRetrySourceId);
        Assert.AreEqual(1L, channel.RetryingDetails);
        Assert.IsTrue(view.Alerts.Any(a => a.Contains("重试时间异常", StringComparison.Ordinal)));
        Assert.IsNotNull(view.OldestReadyReplay);
        Assert.AreEqual(2L, view.OldestReadyReplay.Id);
        Assert.AreEqual(2L, view.OldestReadyReplay.LastId);
        Assert.AreEqual(view.OldestReadyReplay.LastProgressAt, view.OldestReadyReplay.ReadySince);
        Assert.AreEqual(2L, view.AlertItems.Single(item => item.Code == "stalled").JobId);
        Assert.IsTrue(view.Alerts.Any(a => a.Contains("#2 游标长时间未推进", StringComparison.Ordinal)));
        Assert.IsFalse(view.Alerts.Any(a => a.Contains("心跳超时", StringComparison.Ordinal)));
        var jobs = await client.GetFromJsonAsync<ArticleJobView[]>("/api/article-jobs", ct);
        Assert.AreEqual(view.OldestReadyReplay.LastProgressAt, jobs!.Single(j => j.Id == 2).LastProgressAt);

        sql.CommandText = """
            UPDATE sys_article_job SET next_attempt_at=now()-interval '10 seconds' WHERE id=1;
            UPDATE sys_article_job SET status='completed' WHERE id IN (2,3);
            UPDATE data_source SET extra=jsonb_build_object('next_retry_at',now()) WHERE id IN (1,2)
            """;
        await sql.ExecuteNonQueryAsync(ct);
        var resumed = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(resumed);
        Assert.IsNotNull(resumed.OldestReadyReplay);
        Assert.AreEqual(1L, resumed.OldestReadyReplay.Id);
        Assert.IsNull(resumed.OldestReadyReplay.LastProgressAt);
        Assert.AreEqual(0L, resumed.Channels.Single().InvalidRetryDetails);
        Assert.IsNull(resumed.Channels.Single().InvalidRetrySourceId);
        Assert.IsFalse(resumed.Alerts.Any(a => a.Contains("未推进", StringComparison.Ordinal) ||
            a.Contains("重试时间异常", StringComparison.Ordinal)));
    }, services => services.Configure<MonitoringOptions>(o => o.ProcessTimeoutSeconds = 60));

    /// <summary>以相同失败和时限对比三种状态，恢复后只允许原任务换代一次，旧扫描不能覆盖新代次。</summary>
    [TestMethod]
    public async Task ReconciliationHonoursChannelStateAndDeadline()
    {
        var online = new FakeNodeDirectory();
        var node = Guid.NewGuid();
        online.Add(HistoryNode(node, "ready.example"));
        var dispatcher = new FakeNodeDispatcher();
        await WithConsoleAsync(async (_, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('状态','status');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
                    SELECT 1,n::text,'stats.zxfb.list','stats.zxfb.detail' FROM generate_series(1,4)n;
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            var loop = services.GetRequiredService<SchedulerLoop>();
            for (var i = 1; i <= 4; i++)
            {
                Assert.IsNotNull((await loop.RunChannelAsync(i, ct)).TaskId);
            }
            dispatcher.Dispatches.Clear();
            sql.CommandText = """
                UPDATE sys_task SET status='run_failed',update_time=now()-interval '20 minutes',
                    extra=extra||'{"last_error":"数据库操作失败"}'
                """;
            await sql.ExecuteNonQueryAsync(ct);
            var store = services.GetRequiredService<ITaskRepository>();
            var stale = (await store.FindNonTerminalByNodeAsync(node, ct)).ToDictionary(t => t.Id);
            sql.CommandText = """
                UPDATE channel SET status=CASE id WHEN 1 THEN 'paused' WHEN 2 THEN 'retired'
                    WHEN 3 THEN 'active' ELSE 'paused' END;
                UPDATE sys_task SET create_time=now()-interval '8 days' WHERE id=4
                """;
            await sql.ExecuteNonQueryAsync(ct);
            // 选点后渠道改变。仓储写入仍须锁后复核，不能依赖服务层预检。
            foreach (var id in new long[] { 1, 2 })
            {
                Assert.IsFalse(await store.TryRedispatchAsync(stale[id], node, "late", ct));
                Assert.IsFalse(await store.TryAbandonAsync(stale[id], "过期决定", ct));
            }
            var reconciler = services.GetRequiredService<IReconciliationService>();
            for (var pass = 0; pass < 3; pass++)
            {
                await reconciler.ReconcileStaleTasksAsync(ct);
                Assert.AreEqual(stale[1].ExtraJson, (await store.GetAsync(1, ct))?.ExtraJson);
            }
            sql.CommandText = """
                SELECT string_agg(status||'/'||(extra->>'fail_count'),',' ORDER BY id) FROM sys_task
                """;
            Assert.AreEqual("run_failed/0,abandoned/0,pushed/1,abandoned/0", await sql.ExecuteScalarAsync(ct));
            Assert.AreEqual(1, dispatcher.Dispatches.Count);
            sql.CommandText = "UPDATE channel SET status='active' WHERE id=1";
            await sql.ExecuteNonQueryAsync(ct);
            await reconciler.ReconcileStaleTasksAsync(ct);
            await reconciler.ReconcileStaleTasksAsync(ct);
            Assert.AreEqual(2, dispatcher.Dispatches.Count);
            Assert.AreEqual("pushed", (await store.GetAsync(1, ct))?.Status);
            Assert.IsFalse(await store.TryAbandonAsync(stale[1], "旧代次", ct));
            Assert.IsFalse(await store.TryRedispatchAsync(stale[1], node, "old", ct));
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(dispatcher);
        });
    }

    /// <summary>以渠道行锁固定并发顺序，重派事务等到暂停提交后必须按新状态退出。</summary>
    [TestMethod]
    public Task PauseWinsAgainstWaitingRedispatch() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('竞态','race');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'当前','a','b');
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
                VALUES(gen_random_uuid(),'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1}',
                    'run_failed','{"dispatch_token":"before","fail_count":0}')
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var tasks = services.GetRequiredService<ITaskRepository>();
        var attempt = await tasks.GetAsync(1, ct);
        Assert.IsNotNull(attempt);
        await using var pause = await db.BeginTransactionAsync(ct);
        sql.CommandText = "UPDATE channel SET status='paused' WHERE id=1";
        await sql.ExecuteNonQueryAsync(ct);
        var retry = tasks.TryRedispatchAsync(attempt, Guid.NewGuid(), "later", ct);
        var blocked = await WaitForRetryLockAsync(sql, retry, ct);
        await pause.CommitAsync(ct);
        Assert.IsFalse(await retry);
        Assert.IsTrue(blocked);
        Assert.AreEqual(attempt, await tasks.GetAsync(1, ct));
    });

    /// <summary>确认重派确实已在当前连接持有的锁上排队，避免根据固定延时推断执行顺序。</summary>
    private static async Task<bool> WaitForRetryLockAsync(NpgsqlCommand sql, Task retry, CancellationToken ct)
    {
        while (!retry.IsCompleted)
        {
            sql.CommandText = "SELECT pg_stat_clear_snapshot()";
            await sql.ExecuteNonQueryAsync(ct);
            sql.CommandText = "SELECT EXISTS(SELECT FROM pg_stat_activity WHERE pg_backend_pid()=ANY(pg_blocking_pids(pid)))";
            if (await sql.ExecuteScalarAsync(ct) is true)
            {
                return true;
            }
            await Task.Delay(10, ct);
        }
        return false;
    }

    /// <summary>旧库没有推进时间。启动检查须拦截缺列，升级保留旧游标和真实推进记录。</summary>
    [TestMethod]
    public Task ProgressUpgradeIsRepeatable() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var store = services.GetRequiredService<PostgresSchemaCheck>();
        await using var sql = new NpgsqlCommand("""
            ALTER TABLE sys_article_job DROP COLUMN last_progress_at;
            INSERT INTO sys_article_job(kind,status,from_id,to_id,last_id,storage_failures)
            VALUES ('replay','paused',1,10,4,5)
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => store.CheckSchemaAsync(ct));
        var ddl = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "002_sys_tables.sql"), ct);
        sql.CommandText = ddl;
        await sql.ExecuteNonQueryAsync(ct);
        await store.CheckSchemaAsync(ct);
        sql.CommandText = """
            SELECT last_id=4 AND storage_failures=5 AND status='paused' AND last_progress_at IS NULL FROM sys_article_job
            """;
        Assert.AreEqual(true, await sql.ExecuteScalarAsync(ct));
        sql.CommandText = "UPDATE sys_article_job SET last_progress_at=now() RETURNING last_progress_at";
        var progress = await sql.ExecuteScalarAsync(ct);
        Assert.IsNotNull(progress);
        sql.CommandText = ddl;
        await sql.ExecuteNonQueryAsync(ct);
        sql.CommandText = "SELECT last_progress_at FROM sys_article_job WHERE last_id=4 AND status='paused'";
        Assert.AreEqual(progress, await sql.ExecuteScalarAsync(ct));
    });

    private sealed class QueueProbe : IProbeService
    {
        // 第一条连续否认，第二条无应答，第三条确认仍在执行，第四条为暂停渠道。
        public Task<ProbeResult> ProbeAsync(Guid nodeId, long taskId, CancellationToken cancellationToken) =>
            Task.FromResult(new ProbeResult(taskId == 3, taskId is 1 or 4));
    }

    /// <summary>失联不代表执行已终止，退役仅在明确无人持有时提前结束，暂停等待原时限。</summary>
    [TestMethod]
    public Task RetiredRoundRequiresEvidence() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('任务','probe');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,status)
                SELECT 1,n::text,'a','b',CASE WHEN n=4 THEN 'paused' ELSE 'retired' END FROM generate_series(1,4)n;
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra,create_time,update_time)
                SELECT gen_random_uuid(),'channel_round',jsonb_build_object('channel_id',id,'round_type','list','batch_limit',1),
                    'running','{"dispatch_token":"old","fail_count":3}',now()-interval '1 hour',now()-interval '10 minutes'
                FROM channel ORDER BY id
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var reconciler = services.GetRequiredService<IReconciliationService>();
        var tasks = services.GetRequiredService<ITaskRepository>();
        var all = await tasks.FindNonTerminalAsync(ct);
        foreach (var task in all)
        {
            await reconciler.RequeueNodeTasksAsync(task.NodeId, ct);
        }
        Assert.AreEqual(4, (await tasks.FindNonTerminalAsync(ct)).Count);
        await reconciler.ReconcileStaleTasksAsync(ct);
        sql.CommandText = "SELECT string_agg(status,',' ORDER BY id) FROM sys_task";
        Assert.AreEqual("abandoned,running,running,running", await sql.ExecuteScalarAsync(ct));
    }, services =>
    {
        services.Configure<ReconciliationOptions>(o => o.ProbeAttempts = 1);
        services.AddSingleton<IProbeService>(new QueueProbe());
        services.AddSingleton<INodeDispatcher>(new FakeNodeDispatcher());
    });

    private static NodeSnapshot HistoryNode(Guid id, string host) => new(id, "crawler", 0, DateTimeOffset.UtcNow,
        new HashSet<string> { "stats.zxfb.list", "stats.zxfb.detail", "web.json.list", "web.html.detail" },
        1, new HashSet<string> { "www.stats.gov.cn", host });

    /// <summary>更小编号仅能处理受限历史主机，核对前要让出机会，核对后按待办顺序补偿。</summary>
    [TestMethod]
    public async Task ScheduleOldestExecutableHistory()
    {
        var first = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var other = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var online = new FakeNodeDirectory();
        online.Add(HistoryNode(first, "cold.example"));
        online.Add(HistoryNode(other, "ready.example"));
        await WithConsoleAsync(async (_, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('调度','r');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
                    VALUES (1,'当前','stats.zxfb.list','stats.zxfb.detail');
                INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,pending_since,extra)
                    SELECT 1,h,'web.json.list','web.html.detail','a',now()-n*interval '1 hour',
                        jsonb_build_object('wait_host',h) FROM (VALUES ('cold.example',2),('ready.example',1)) v(h,n);
                INSERT INTO sys_host_cooldown(host,lease_token,lease_until)
                    VALUES ('cold.example',gen_random_uuid(),now()-interval '1 hour')
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            var loop = services.GetRequiredService<SchedulerLoop>();
            async Task CheckAsync(Guid expected, string setup)
            {
                sql.CommandText = "UPDATE sys_task SET status='abandoned' WHERE status='pushed';" + setup;
                await sql.ExecuteNonQueryAsync(ct);
                Assert.IsNotNull((await loop.RunChannelAsync(1, ct)).TaskId);
                sql.CommandText = "SELECT node_id FROM sys_task ORDER BY id DESC LIMIT 1";
                Assert.AreEqual(expected, await sql.ExecuteScalarAsync(ct));
            }
            for (var i = 0; i < 5; i++)
            {
                await CheckAsync(other, "");
            }
            await CheckAsync(other, "UPDATE sys_host_cooldown SET lease_token=NULL,lease_until=NULL,last_error='来源限流',cooldown_until=now()+interval '1 hour'");
            await CheckAsync(first, "UPDATE sys_host_cooldown SET cooldown_until=now()");
            await CheckAsync(other, """UPDATE data_source SET extra=extra||'{"fail_count":"bad"}' WHERE id=1""");
            await CheckAsync(first, "UPDATE data_source SET extra=extra-'fail_count' WHERE id=1");
            await CheckAsync(other, "UPDATE data_source SET retry_queued_at=now() WHERE id=1");
            await CheckAsync(other, """
                UPDATE data_source SET retry_queued_at=NULL,exec_status='failed',extra=extra||'{"next_retry_at":"invalid"}' WHERE id=1
                """);
            await CheckAsync(other, "UPDATE data_source SET extra=extra||jsonb_build_object('next_retry_at',now()+interval '1 hour') WHERE id=1");
            await CheckAsync(first, "UPDATE data_source SET extra=extra-'next_retry_at' WHERE id=1");
            await CheckAsync(other, $"""
                INSERT INTO sys_detail_fault(source_id,input_hash,attempts,last_error)
                    SELECT id,{DetailInputs.Hash},5,'存储拒写' FROM data_source s WHERE s.id=1
                """);
            await CheckAsync(first, "UPDATE data_source SET raw='changed' WHERE id=1");
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(new FakeNodeDispatcher());
        });
    }
}
