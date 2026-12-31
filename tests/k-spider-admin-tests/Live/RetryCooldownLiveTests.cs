using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>列表等待不改变整轮时限，也不阻挡尚未执行的推送失败任务。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task RetryCooldownPreservesDeadlineAndPushRetries(bool expired)
    {
        var online = new FakeNodeDirectory();
        online.Add(HistoryNode(Guid.NewGuid(), "ready.example"));
        var dispatcher = new FakeNodeDispatcher();
        await WithConsoleAsync(async (_, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('期限','deadline');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
                    SELECT 1,n::text,'stats.zxfb.list','stats.zxfb.detail' FROM generate_series(1,2)n
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            var loop = services.GetRequiredService<SchedulerLoop>();
            Assert.IsNotNull((await loop.RunChannelAsync(1, ct)).TaskId);
            Assert.IsNotNull((await loop.RunChannelAsync(2, ct)).TaskId);
            dispatcher.Dispatches.Clear();
            sql.CommandText = """
                UPDATE sys_task SET status='run_failed',create_time=now()-interval '8 days' WHERE id=1;
                UPDATE sys_task SET status='push_failed',update_time=now()-interval '20 minutes' WHERE id=2;
                INSERT INTO sys_host_cooldown(host,cooldown_until,last_error)
                    VALUES ('www.stats.gov.cn',now()+interval '20 minutes','来源限流')
                """;
            await sql.ExecuteNonQueryAsync(ct);
            if (expired)
            {
                sql.CommandText = """
                    UPDATE sys_host_cooldown SET cooldown_until=NULL,last_error=NULL,
                        lease_token=gen_random_uuid(),lease_until=now()-interval '1 minute'
                    """;
                await sql.ExecuteNonQueryAsync(ct);
            }
            var reconcile = services.GetRequiredService<IReconciliationService>();
            await reconcile.ReconcileStaleTasksAsync(ct);
            sql.CommandText = "SELECT string_agg(status||'/'||(extra->>'fail_count'),',' ORDER BY id) FROM sys_task";
            Assert.AreEqual("abandoned/0,pushed/1", await sql.ExecuteScalarAsync(ct));
            Assert.AreEqual(1, dispatcher.Dispatches.Count);

            // 正常 HTTP 尚在许可窗口内，仍由网关的短时交接处理，不能被误判为永久待核对。
            sql.CommandText = """
                UPDATE sys_task SET status='run_failed',update_time=now()-interval '20 minutes' WHERE id=2;
                UPDATE sys_host_cooldown SET cooldown_until=NULL,last_error=NULL,
                    lease_token=gen_random_uuid(),lease_until=now()+interval '1 minute'
                """;
            await sql.ExecuteNonQueryAsync(ct);
            await reconcile.ReconcileStaleTasksAsync(ct);
            sql.CommandText = "SELECT status||'/'||(extra->>'fail_count') FROM sys_task WHERE id=2";
            Assert.AreEqual("pushed/2", await sql.ExecuteScalarAsync(ct));
            Assert.AreEqual(2, dispatcher.Dispatches.Count);
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(dispatcher);
        });
    }

    /// <summary>旧任务按冻结的来源判断。冷却期间只有追新且目标节点确有可执行异域待办时才自动换代。</summary>
    [TestMethod]
    [DataRow("skip", false)]
    [DataRow("overwrite", false)]
    [DataRow("append", false)]
    [DataRow("skip", true)]
    [DataRow("overwrite", true)]
    [DataRow("append", true)]
    public async Task RetryCooldownUsesFrozenHostAndExecutableHistory(string mode, bool expired)
    {
        var online = new FakeNodeDirectory();
        var node = Guid.NewGuid();
        online.Add(HistoryNode(node, "ready.example"));
        var dispatcher = new FakeNodeDispatcher();
        await WithConsoleAsync(async (_, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('冷却','cold');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,write_mode)
                    VALUES (1,'旧源','stats.zxfb.list','stats.zxfb.detail',@mode)
                """, db);
            sql.Parameters.AddWithValue("mode", mode);
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsNotNull((await services.GetRequiredService<SchedulerLoop>().RunChannelAsync(1, ct)).TaskId);
            dispatcher.Dispatches.Clear();
            sql.CommandText = """
                UPDATE sys_task SET status='run_failed',update_time=now()-interval '20 minutes';
                UPDATE channel SET source_adapter='web.json.list',detail_adapter='web.html.detail';
                INSERT INTO sys_host_cooldown(host,cooldown_until,last_error)
                    VALUES ('www.stats.gov.cn',now()+interval '20 minutes','来源限流');
                INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,pending_since,extra)
                    VALUES (1,'同域','stats.zxfb.list','stats.zxfb.detail','a',now(),'{}'),
                           (1,'异域','web.json.list','web.html.detail','b',now()+interval '1 hour',
                             '{"crawl":{"list_url":"https://ready.example/list"},"wait_host":"ready.example"}')
                """;
            await sql.ExecuteNonQueryAsync(ct);
            if (expired)
            {
                // 只剩过期许可，列表主机无法发出请求。用同一组断言核对异域回填的全部前提。
                sql.CommandText = """
                    UPDATE sys_host_cooldown SET cooldown_until=NULL,last_error=NULL,
                        lease_token=gen_random_uuid(),lease_until=now()-interval '1 minute'
                    """;
                await sql.ExecuteNonQueryAsync(ct);
            }
            var tasks = services.GetRequiredService<ITaskRepository>();
            var original = (await tasks.GetAsync(1, ct))!;
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, node, "early", ct));
            // 过期但未核对的许可仍属于原请求，不能当成可领取的历史主机。
            sql.CommandText = """
                UPDATE data_source SET pending_since=now();
                INSERT INTO sys_host_cooldown(host,lease_token,lease_until)
                    VALUES ('ready.example',gen_random_uuid(),now()-interval '1 minute')
                """;
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, node, "held", ct));
            sql.CommandText = """
                UPDATE sys_host_cooldown SET lease_token=NULL,lease_until=NULL,
                    cooldown_until=now()+interval '5 minutes',last_error='详情限流' WHERE host='ready.example'
                """;
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, node, "cold-detail", ct));
            sql.CommandText = "UPDATE sys_host_cooldown SET cooldown_until=now() WHERE host='ready.example'";
            await sql.ExecuteNonQueryAsync(ct);
            var other = Guid.NewGuid();
            online.Add(HistoryNode(other, "wrong.example"));
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, other, "wrong-host", ct));
            online.Add(HistoryNode(other, "ready.example") with
            {
                AdapterCodes = new HashSet<string> { "stats.zxfb.list", "stats.zxfb.detail" }
            });
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, other, "wrong-adapter", ct));
            Assert.AreEqual(original, await tasks.GetAsync(1, ct));

            await services.GetRequiredService<IReconciliationService>().ReconcileStaleTasksAsync(ct);
            if (mode == "skip")
            {
                Assert.AreEqual(1, dispatcher.Dispatches.Count);
                var resumed = (await tasks.GetAsync(1, ct))!;
                Assert.AreEqual("pushed", resumed.Status);
                Assert.AreEqual(node, resumed.NodeId);
            }
            else
            {
                Assert.AreEqual(0, dispatcher.Dispatches.Count);
                Assert.AreEqual(original, await tasks.GetAsync(1, ct));
                Assert.IsTrue(await tasks.TryRedispatchAsync(original, node, "manual", ct, manual: true));
            }
            sql.CommandText = "SELECT extra->>'fail_count' FROM sys_task WHERE id=1";
            Assert.AreEqual(mode == "skip" ? "1" : "0", await sql.ExecuteScalarAsync(ct));
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(dispatcher);
        });
    }

    /// <summary>让目标节点在容量锁排队期间重连。只按锁后的实际能力放行冷却期间的异域回填。</summary>
    [TestMethod]
    [DataRow("lost-host", false)]
    [DataRow("lost-version", false)]
    [DataRow("offline", false)]
    [DataRow("gained", true)]
    [DataRow("clear", true)]
    [DataRow("full", false)]
    public async Task RetryCooldownChecksCapabilitiesAfterCapacityLock(string change, bool allowed)
    {
        var online = new FakeNodeDirectory();
        var node = Guid.NewGuid();
        var capable = HistoryNode(node, "ready.example");
        var limited = HistoryNode(node, "other.example");
        online.Add(change == "gained" ? limited : capable);
        await WithConsoleAsync(async (_, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('换代','reconnect');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,write_mode)
                    VALUES (1,'追新','stats.zxfb.list','stats.zxfb.detail','skip')
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsNotNull((await services.GetRequiredService<SchedulerLoop>().RunChannelAsync(1, ct)).TaskId);
            sql.CommandText = """
                UPDATE sys_task SET status='run_failed';
                INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,pending_since,extra)
                    VALUES (1,'异域','web.json.list','web.html.detail','b',now(),
                            '{"crawl":{"list_url":"https://ready.example/list"}}')
                """;
            await sql.ExecuteNonQueryAsync(ct);
            var tasks = services.GetRequiredService<ITaskRepository>();
            var original = (await tasks.GetAsync(1, ct))!;
            await using var block = await db.BeginTransactionAsync(ct);
            sql.CommandText = "SELECT pg_advisory_xact_lock(hashtextextended(@node::text,3737))";
            sql.Parameters.AddWithValue("node", node);
            await sql.ExecuteNonQueryAsync(ct);
            var before = online.Lookups;
            var retry = tasks.TryRedispatchAsync(original, node, "next", ct);
            var blocked = await WaitForRetryLockAsync(sql, retry, ct);
            await ChangeWaitingTargetAsync(change, sql, online, capable, limited, ct);
            await block.CommitAsync(ct);

            Assert.AreEqual(allowed, await retry);
            Assert.IsTrue(blocked);
            Assert.AreEqual(before + (change == "full" ? 0 : 1), online.Lookups);
            var guard = services.GetRequiredService<ChannelRoundGuard>();
            Assert.IsTrue(guard.TryGetActiveTaskId(1, out var owner));
            Assert.AreEqual(original.Id, owner);
            if (!allowed)
            {
                // 完整行相等还覆盖令牌、计数、原节点和更新时间。
                Assert.AreEqual(original, await tasks.GetAsync(1, ct));
                return;
            }
            sql.CommandText = """
                SELECT status='pushing' AND node_id=@node AND extra @> '{"dispatch_token":"next","fail_count":1}'
                FROM sys_task WHERE id=1
                """;
            Assert.AreEqual(true, await sql.ExecuteScalarAsync(ct));
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, node, "stale", ct));
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(new FakeNodeDispatcher());
            services.Configure<SchedulerOptions>(options => options.MaxInFlightPerNode = 1);
        });
    }

    /// <summary>容量和冷却都在重派排队之后改变，确保使用锁后的数据库状态和节点能力。</summary>
    private static async Task ChangeWaitingTargetAsync(string change, NpgsqlCommand sql, FakeNodeDirectory online,
        NodeSnapshot capable, NodeSnapshot limited, CancellationToken ct)
    {
        if (change == "full")
        {
            // 让另一渠道先占满节点。必须在读取节点能力之前退出。
            sql.CommandText = """
                INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
                VALUES (@node,'channel_round','{"channel_id":2,"round_type":"list","batch_limit":1}',
                        'pushed','{"dispatch_token":"occupied"}')
                """;
            await sql.ExecuteNonQueryAsync(ct);
            return;
        }

        // 未冷却时，历史详情能力缺失不能拦截正常的列表重试。
        if (change != "clear")
        {
            sql.CommandText = """
                INSERT INTO sys_host_cooldown(host,cooldown_until,last_error)
                VALUES ('www.stats.gov.cn',now()+interval '20 minutes','冷却')
                """;
            await sql.ExecuteNonQueryAsync(ct);
        }
        if (change == "offline")
        {
            online.MarkOffline(capable.NodeId);
            return;
        }
        online.Add(change switch
        {
            "lost-version" => capable with { ExecutionVersion = 0 },
            "gained" => capable,
            _ => limited,
        });
    }
}
