using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Grpc.Execution;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>仅统计不能继续累加的未成功行，不泄漏原始值。修复计数后原有时间退避仍然生效。</summary>
    [TestMethod]
    public Task InvalidFailureCountsAreActionable() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('计数','count');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'新闻','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,exec_status,extra)
                SELECT 1,n::text,'s','d','','failed',jsonb_build_object('fail_count',v,'next_retry_at',now()+interval '1 hour')
                FROM jsonb_array_elements('[0, "bad", null, -1, 1.5, 2147483647, "999999999999999999999999", "123", 2147483646]')
                    WITH ORDINALITY valueset(v,n) ORDER BY n;
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,exec_status,extra)
                VALUES (1,'done','s','d','','success','{"fail_count":-1}'),(1,'new','s','d','','pending','{}');
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        var channel = view!.Channels.Single();
        Assert.AreEqual(6L, channel.InvalidFailureCountDetails);
        Assert.AreEqual(2L, channel.InvalidFailureCountSourceId);
        Assert.AreEqual(3L, channel.RetryingDetails);
        Assert.IsTrue(view.Alerts.Any(a => a.Contains("失败计数异常，请核对资源 #2", StringComparison.Ordinal)));
        sql.CommandText = "UPDATE data_source SET extra=extra-'fail_count' WHERE id BETWEEN 2 AND 7";
        await sql.ExecuteNonQueryAsync(ct);
        var fixedView = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.AreEqual(0L, fixedView!.Channels.Single().InvalidFailureCountDetails);
        Assert.IsNull(fixedView.Channels.Single().InvalidFailureCountSourceId);
        Assert.AreEqual(9L, fixedView.Channels.Single().RetryingDetails);
        Assert.IsFalse(fixedView.Alerts.Any(a => a.Contains("失败计数异常", StringComparison.Ordinal)));
    });

    /// <summary>恢复只重开就绪窗口。游标、历史推进和等待总年龄保持原义，普通更新不能遮住再次停滞。</summary>
    [TestMethod]
    public Task ResumeRestartsReadyWindow() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO sys_article_job(kind,status,from_id,to_id,last_id,create_time,last_progress_at,storage_failures)
                VALUES ('replay','paused',1,9,1,now()-interval '2 days',now()-interval '1 day',5);
            INSERT INTO sys_article_job(kind,status,pending_count) VALUES ('incremental','completed',0);
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        using var resumed = await client.PostAsync("/api/article-jobs/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.NoContent, resumed.StatusCode);
        var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        var ready = view!.OldestReadyReplay!;
        Assert.AreEqual(1L, ready.LastId);
        Assert.IsTrue(ready.ReadySince > ready.LastProgressAt);
        Assert.IsTrue(view.OldestQueuedAt < ready.LastProgressAt);
        Assert.IsFalse(view.Alerts.Any(a => a.Contains("游标长时间未推进", StringComparison.Ordinal)));
        sql.CommandText = "UPDATE sys_article_job SET resumed_at=now()-interval '1 hour',update_time=now() WHERE id=1";
        await sql.ExecuteNonQueryAsync(ct);
        using var conflict = await client.PostAsync("/api/article-jobs/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        var stale = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.AreEqual(ready.LastProgressAt, stale!.OldestReadyReplay!.LastProgressAt);
        Assert.IsTrue(stale.Alerts.Any(a => a.Contains("游标长时间未推进", StringComparison.Ordinal)));
    });

    /// <summary>无该列的旧作业不伪造恢复时刻，重复基线升级保留已有值。</summary>
    [TestMethod]
    public Task ResumeUpgradeIsRepeatable() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var store = services.GetRequiredService<PostgresSchemaCheck>();
        await using var sql = new NpgsqlCommand("""
            ALTER TABLE sys_article_job DROP COLUMN IF EXISTS resumed_at;
            INSERT INTO sys_article_job(kind,status,from_id,to_id,last_id) VALUES ('replay','queued',1,9,2)
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => store.CheckSchemaAsync(ct));
        var ddl = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "002_sys_tables.sql"), ct);
        sql.CommandText = ddl;
        await sql.ExecuteNonQueryAsync(ct);
        await store.CheckSchemaAsync(ct);
        sql.CommandText = "UPDATE sys_article_job SET resumed_at=now() WHERE resumed_at IS NULL RETURNING resumed_at";
        var restored = await sql.ExecuteScalarAsync(ct);
        Assert.IsInstanceOfType<DateTime>(restored);
        sql.CommandText = ddl;
        await sql.ExecuteNonQueryAsync(ct);
        sql.CommandText = "SELECT resumed_at FROM sys_article_job WHERE last_id=2";
        Assert.AreEqual(restored, await sql.ExecuteScalarAsync(ct));
    });

    /// <summary>故障分页只指向当前版本，恢复和换版竞争时旧按钮不能恢复新故障。</summary>
    [TestMethod]
    public Task IncrementalFaultsAndRoundOutputAreVersioned() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule)
            VALUES (1,'测试','s','d','{"enabled":true,"interval_seconds":60}');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,extra)
            VALUES (1,'a','s','abc','d','{"wait_host":"www.stats.gov.cn"}');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,create_time)
            SELECT 1,1,n::text,'https://www.stats.gov.cn/test','stats.zxfb.detail','abc',now()-interval '4 days'
            FROM generate_series(1,2) n;
            INSERT INTO sys_article_fault(detail_id,input_time,parser_code,parser_version,attempts,last_error)
            SELECT id,update_time,'stats.zxfb',2,5,'拒写' FROM data_detail ORDER BY id;
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (gen_random_uuid(),'channel_round','{"channel_id":1}','running',
                '{"discovered":16,"unique_links":14,"listed":5,"added":2,"updated":3}');
            """, db);
        await command.ExecuteNonQueryAsync(ct);
        var ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(ops);
        // 手动与自动建单都要优先补齐旧详情，但不能派给只满足旧域名的节点。
        var repository = services.GetRequiredService<IChannelRepository>();
        var manual = await repository.GetAsync(1, ct);
        var scheduled = (await repository.ListActiveForSchedulingAsync(ct)).Single();
        var ready = new NodeSnapshot(Guid.NewGuid(), "crawler", 1, DateTimeOffset.UtcNow,
            new HashSet<string> { "s", "d", "new.list", "new.detail" }, 1, new HashSet<string> { "www.stats.gov.cn" });
        var idle = ready with { NodeId = Guid.NewGuid(), RunningTasks = 0, AllowedHosts = new HashSet<string>() };
        var oldOnly = ready with { NodeId = Guid.NewGuid(), RunningTasks = 0, AdapterCodes = new HashSet<string> { "s", "d" } };
        var execution = new ChannelExecution(1, "new.list", "new.detail", "skip", null);
        foreach (var record in new[] { manual!, scheduled })
        {
            Assert.AreSame(ready, NodeSelector.Select([idle, ready, oldOnly], execution, record.Waiting));
            Assert.AreSame(idle, NodeSelector.Select([idle, oldOnly], execution, record.Waiting));
        }
        Assert.AreEqual(2L, ops.IncrementalFaults);
        Assert.IsTrue(ops.Alerts.Any(a => a.Contains("任务 #1", StringComparison.Ordinal)));
        var channel = ops.Channels.Single();
        Assert.IsTrue(channel.NoNewData);
        Assert.IsFalse(channel.Stale);
        Assert.AreEqual((1L, 16L, 14L, 5L, 2L, 3L), (channel.BlockedDetails, channel.Discovered, channel.UniqueLinks, channel.Listed, channel.Added, channel.Updated));
        var rows = await client.GetFromJsonAsync<ArticleFaultView[]>("/api/article-faults?after=1", ct);
        Assert.AreEqual(2L, rows!.Single().Id);
        command.CommandText = "UPDATE data_detail SET update_time=clock_timestamp() WHERE id=2";
        await command.ExecuteNonQueryAsync(ct);
        using var stale = await client.PostAsync("/api/article-faults/2/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        using var resumed = await client.PostAsync("/api/article-faults/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.NoContent, resumed.StatusCode);
        using var repeat = await client.PostAsync("/api/article-faults/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, repeat.StatusCode);
        Assert.IsEmpty((await client.GetFromJsonAsync<ArticleFaultView[]>("/api/article-faults", ct))!);
    });

    /// <summary>首屏失败也必须可见。只有当前输入且已经暂停的编号可以恢复。</summary>
    [TestMethod]
    public Task DetailFaultsRespectInputAndPauseState() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var command = new NpgsqlCommand($$"""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,extra)
            SELECT 1,n::text,'s','abc','d','{"fail_count":2}' FROM generate_series(1,3) n;
            INSERT INTO sys_detail_fault(source_id,input_hash,attempts,last_error,next_attempt_at)
            SELECT s.id,{{DetailInputs.Hash}},CASE WHEN s.id=3 THEN 1 ELSE 5 END,'拒写',
                CASE WHEN s.id=3 THEN now()+interval '5 seconds' END FROM data_source s ORDER BY s.id;
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (gen_random_uuid(),'channel_round','{"channel_id":1}','run_failed',
                '{"completed_pages":0,"failed_page":1,"list_complete":false}');
            """, db);
        await command.ExecuteNonQueryAsync(ct);
        var ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(ops);
        Assert.AreEqual(3L, ops.DetailFaults);
        Assert.AreEqual(3L, ops.Channels.Single().IsolatedDetails);
        Assert.IsTrue(ops.Alerts.Any(a => a.Contains("详情写入受阻 3", StringComparison.Ordinal)));
        var channel = ops.Channels.Single();
        Assert.AreEqual(0, channel.CompletedPages);
        Assert.AreEqual(1, channel.FailedPage);
        Assert.IsFalse(channel.ListComplete);
        Assert.IsNull(channel.ListStopReason);
        // 旧报告保留原字段。无法确认结果时不得投影成已失败的页码。
        command.CommandText = """
            UPDATE sys_task SET extra='{"list_complete":false,"completed_pages":0,"list_stop_reason":"unknown"}'
            """;
        await command.ExecuteNonQueryAsync(ct);
        var uncertain = (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.Channels.Single();
        Assert.AreEqual("unknown", uncertain.ListStopReason);
        Assert.IsNull(uncertain.FailedPage);
        var rows = await client.GetFromJsonAsync<DetailFaultView[]>("/api/detail-faults?after=1", ct);
        Assert.IsNotNull(rows);
        Assert.HasCount(2, rows);
        Assert.AreEqual(2L, rows[0].SourceId);
        Assert.IsNull(rows[0].NextAttemptAt);
        Assert.IsNotNull(rows[1].NextAttemptAt);
        command.CommandText = "UPDATE data_source SET raw='changed' WHERE id=2";
        await command.ExecuteNonQueryAsync(ct);
        using var invalid = await client.GetAsync("/api/detail-faults?after=-1", ct);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var stale = await client.PostAsync("/api/detail-faults/2/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        using var waiting = await client.PostAsync("/api/detail-faults/3/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, waiting.StatusCode);
        using var resumed = await client.PostAsync("/api/detail-faults/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.NoContent, resumed.StatusCode);
        using var repeat = await client.PostAsync("/api/detail-faults/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, repeat.StatusCode);
        Assert.AreEqual(1L, (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.DetailFaults);
        Assert.AreEqual(3L, (await client.GetFromJsonAsync<DetailFaultView[]>("/api/detail-faults", ct))!.Single().Id);
        command.CommandText = "SELECT extra->>'fail_count' FROM data_source WHERE id=1";
        Assert.AreEqual("2", await command.ExecuteScalarAsync(ct));
    });
}
