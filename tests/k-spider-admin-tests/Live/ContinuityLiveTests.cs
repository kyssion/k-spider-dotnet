using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>还原旧库同渠道的两条在途记录，内存映射是否已恢复不影响派发边界。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ConflictingRoundsPreserveAttemptUntilCancelled(bool restored)
    {
        var online = new TestSupport.FakeNodeDirectory();
        online.Add(new NodeSnapshot(Guid.NewGuid(), "crawler", 0, DateTimeOffset.UtcNow,
            new HashSet<string> { "stats.zxfb.list", "stats.zxfb.detail" }, 1, new HashSet<string> { "www.stats.gov.cn" }));
        var dispatcher = new TestSupport.FakeNodeDispatcher();
        await WithConsoleAsync(async (client, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('调度','old');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'历史','stats.zxfb.list','stats.zxfb.detail');
                INSERT INTO sys_task(node_id,task_type,task_detail,status,extra,create_time,update_time)
                VALUES(gen_random_uuid(),'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1}','running','{"dispatch_token":"current","fail_count":0}',now()-interval '15 minutes',now()),
                      (gen_random_uuid(),'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1}','run_failed','{"dispatch_token":"old","fail_count":0}',now()-interval '12 minutes',now()-interval '10 minutes');
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            var guard = services.GetRequiredService<ChannelRoundGuard>();
            if (restored)
            {
                await guard.RestoreFromTasksAsync(services.GetRequiredService<ITaskRepository>(), ct);
            }
            var reconciler = services.GetRequiredService<IReconciliationService>();
            await reconciler.ReconcileStaleTasksAsync(ct);
            sql.CommandText = """
                SELECT string_agg(status || '/' || (extra->>'fail_count') || '/' || (extra->>'dispatch_token'), ',' ORDER BY id)
                FROM sys_task
                """;
            Assert.AreEqual("running/0/current,run_failed/0/old", await sql.ExecuteScalarAsync(ct));
            Assert.IsEmpty(dispatcher.Dispatches);
            var before = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
            Assert.IsNotNull(before);
            var conflict = before.AlertItems.Single(item => item.Key == "conflict:1");
            Assert.AreEqual("critical", conflict.Severity);
            Assert.AreEqual("conflict", conflict.Code);
            Assert.AreEqual(1L, conflict.ChannelId);
            CollectionAssert.AreEqual(new long[] { 1, 2 }, conflict.TaskIds!.ToArray());
            Assert.IsTrue(before.Alerts.Any(a => a.Contains("渠道 1 在途任务冲突 #1、#2", StringComparison.Ordinal)));
            // 模拟其他管理进程已取消原任务，本机只持有旧映射。
            sql.CommandText = "UPDATE sys_task SET status='cancelled' WHERE id=1";
            await sql.ExecuteNonQueryAsync(ct);
            await reconciler.ReconcileStaleTasksAsync(ct);
            Assert.AreEqual(1, dispatcher.Dispatches.Count);
            sql.CommandText = "SELECT extra->>'fail_count' FROM sys_task WHERE id=2";
            Assert.AreEqual("1", await sql.ExecuteScalarAsync(ct));
            var after = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
            Assert.IsNotNull(after);
            Assert.IsFalse(after.Alerts.Any(a => a.Contains("在途任务冲突", StringComparison.Ordinal)));
        }, registrations =>
        {
            registrations.AddSingleton<INodeDirectory>(online);
            registrations.AddSingleton<INodeDispatcher>(dispatcher);
        });
    }

    /// <summary>最新尝试未写出报告时仍可追查，近期有成功也须报告超龄待办，阈值可调整。</summary>
    [TestMethod]
    [DataRow(24, true)]
    [DataRow(361, false)]
    public Task RecentSuccessDoesNotMaskBacklog(int hours, bool overdue) => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('测试','r');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,write_mode,schedule,create_time)
            VALUES(1,'更新','stats.zxfb.list','stats.zxfb.detail','skip','{"enabled":true,"interval_seconds":60}',now()-interval '30 days');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,exec_status)
            VALUES (1,'ok','stats.zxfb.list','stats.zxfb.detail','abc','success');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            VALUES (1,1,'ok','https://www.stats.gov.cn/sj/zxfb/','stats.zxfb.detail','abc');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,exec_status,pending_since,create_time)
            SELECT 1,'pending-'||n,'stats.zxfb.list','stats.zxfb.detail','abc','pending',now()-interval '15 days',now()-interval '15 days' FROM generate_series(1,1000) n;
            INSERT INTO sys_article_job(kind,status,pending_count) VALUES('incremental','completed',1);
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (gen_random_uuid(),'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1}','success','{"discovered":1,"listed":1,"added":1,"completed_pages":1,"list_stop_reason":"completed","list_complete":true}'),
            (gen_random_uuid(),'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1}','run_failed','{"dispatch_token":"initial","last_error":"来源响应 HTTP 503"}');
            INSERT INTO sys_host_cooldown(host,cooldown_until,last_error) VALUES ('www.stats.gov.cn',now()+interval '20 minutes','来源响应 HTTP 503');
            UPDATE data_source SET extra='{"wait_host":"www.stats.gov.cn"}' WHERE id=2;
            UPDATE data_source SET exec_status='failed',extra=jsonb_build_object('next_retry_at',
                CASE WHEN id=3 THEN now()+interval '1 hour' ELSE now()-interval '1 minute' END) WHERE id IN (3,4);
            UPDATE data_source SET exec_status='failed',extra='{"next_retry_at":"2026-13-88T12:30:00Z"}' WHERE id=5;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var data = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(data);
        var channel = data.Channels.Single();
        Assert.AreEqual(2L, channel.LatestTaskId);
        Assert.AreEqual("run_failed", channel.LatestTaskStatus);
        Assert.AreEqual("来源响应 HTTP 503", channel.LatestTaskError);
        Assert.IsNotNull(channel.LatestTaskAt);
        Assert.AreEqual(1L, channel.ReportTaskId);
        Assert.AreEqual("completed", channel.ListStopReason);
        Assert.AreEqual(1L, channel.Added);
        Assert.IsFalse(channel.NoNewData);
        Assert.IsFalse(channel.Stale);
        Assert.AreEqual(1000L, channel.PendingDetails);
        Assert.AreEqual(1L, channel.RetryingDetails);
        Assert.AreEqual(1L, channel.BlockedDetails);
        Assert.AreEqual(overdue, data.Alerts.Any(a => a.Contains("详情积压", StringComparison.Ordinal)));
        Assert.IsTrue(data.Alerts.Any(a => a.Contains("www.stats.gov.cn 冷却中", StringComparison.Ordinal)));
        Assert.IsNull(data.HostWaits.Single().ReviewId);
        seed.CommandText = "UPDATE channel SET status='paused'";
        await seed.ExecuteNonQueryAsync(ct);
        var paused = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(paused);
        Assert.IsFalse(paused.Alerts.Any(a => a.Contains("详情积压", StringComparison.Ordinal)));
    }, registrations =>
    {
        if (hours != 24)
        {
            registrations.Configure<MonitoringOptions>(o => o.DetailBacklogHours = hours);
        }
    });

    /// <summary>仅有恢复列不足以保证一次核对只解除一条记录，缺失唯一键时必须阻止启动。</summary>
    [TestMethod]
    public Task ReviewIdentifierRequiresUniqueIndex() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var repository = services.GetRequiredService<PostgresOperationsRepository>();
        await repository.CheckSchemaAsync(ct);
        await using var change = new NpgsqlCommand("DROP INDEX sys_host_review_idx", db);
        await change.ExecuteNonQueryAsync(ct);
        await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => repository.CheckSchemaAsync(ct));
    });

    /// <summary>恢复编号仅可用于本次过期许可，API 不得暴露令牌或越过已知冷却。</summary>
    [TestMethod]
    public Task HostReviewIsBoundToExpiredPermit() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        var token = Guid.NewGuid();
        var cooling = Guid.NewGuid();
        var active = Guid.NewGuid();
        await using var seed = new NpgsqlCommand("""
            INSERT INTO sys_host_cooldown(host,lease_token,lease_until,review_id,cooldown_until,last_error)
            VALUES ('review.example',@token,now()-interval '1 minute',gen_random_uuid(),NULL,NULL),
                ('active.example',gen_random_uuid(),now()+interval '1 minute',@active,NULL,NULL),
                ('cold.example',gen_random_uuid(),now()-interval '1 minute',@cooling,now()+interval '1 hour','来源响应 HTTP 429')
            """, db);
        seed.Parameters.AddWithValue("token", token);
        seed.Parameters.AddWithValue("cooling", cooling);
        seed.Parameters.AddWithValue("active", active);
        await seed.ExecuteNonQueryAsync(ct);
        var raw = await client.GetStringAsync("/api/operations", ct);
        Assert.IsFalse(raw.Contains(token.ToString(), StringComparison.OrdinalIgnoreCase));
        var data = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(data);
        Assert.AreEqual(2, data.HostWaits.Count);
        Assert.IsNull(data.HostWaits.Single(h => h.Host == "cold.example").ReviewId);
        var review = data.HostWaits.Single(h => h.Host == "review.example").ReviewId;
        Assert.IsNotNull(review);
        Assert.IsTrue(data.Alerts.Any(a => a.Contains("review.example 许可释放未确认", StringComparison.Ordinal)));
        async Task<HttpStatusCode> Resume(string id)
        {
            using var response = await client.PostAsync($"/api/host-reviews/{id}/resume", null, ct);
            return response.StatusCode;
        }
        Assert.AreEqual(HttpStatusCode.BadRequest, await Resume("bad"));
        Assert.AreEqual(HttpStatusCode.Conflict, await Resume(active.ToString()));
        Assert.AreEqual(HttpStatusCode.Conflict, await Resume(cooling.ToString()));
        Assert.AreEqual(HttpStatusCode.Conflict, await Resume(token.ToString()));
        Assert.AreEqual(HttpStatusCode.NoContent, await Resume(review.Value.ToString()));
        seed.CommandText = "SELECT count(*) FROM sys_host_cooldown WHERE lease_token IS NULL";
        Assert.AreEqual(1L, await seed.ExecuteScalarAsync(ct));
        seed.CommandText = """
            UPDATE sys_host_cooldown SET lease_token=gen_random_uuid(),lease_until=now()-interval '1 minute' WHERE host='review.example'
            """;
        await seed.ExecuteNonQueryAsync(ct);
        Assert.AreEqual(HttpStatusCode.Conflict, await Resume(review.Value.ToString()));
    });
}
