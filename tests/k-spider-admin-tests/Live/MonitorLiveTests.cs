using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>左连接没有渠道时仍应返回一份全局汇总，页面和后台读取都不能产生样本。</summary>
    [TestMethod]
    public Task EmptyChannelsKeepHeartbeatAndReplaySummary() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO sys_article_job(kind,status,pending_count,fresh_pending,upgrade_pending,retry_pending)
            VALUES ('incremental','completed',17,9,5,3);
            INSERT INTO sys_article_job(kind,status,from_id,to_id,last_id)
            VALUES ('replay','queued',1,20,7),('replay','paused',21,30,20);
            """, db);
        await sql.ExecuteNonQueryAsync(ct);

        var page = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(page);
        var monitor = await services.GetRequiredService<OperationsQuery>().ReadAsync(ct, preview: false);
        foreach (var view in new[] { page, monitor })
        {
            Assert.IsEmpty(view.Channels);
            Assert.AreEqual(17L, view.Pending);
            Assert.IsNotNull(view.Incremental);
            Assert.AreEqual((9L, 5L, 3L), (view.Incremental.FreshPending, view.Incremental.UpgradePending, view.Incremental.RetryPending));
            Assert.AreEqual((1L, 1L), (view.QueuedJobs, view.PausedJobs));
            Assert.IsNotNull(view.OldestReadyReplay);
            Assert.AreEqual(7L, view.OldestReadyReplay.LastId);
        }
        sql.CommandText = "SELECT count(*) FROM sys_monitor_sample";
        Assert.AreEqual(0L, await sql.ExecuteScalarAsync(ct));
    });

    /// <summary>原文更新后同一资源再次隔离，旧页面提交的恢复编号不能删除新的隔离记录。</summary>
    [TestMethod]
    public Task ReplacedDetailFaultRequiresNewRecoveryId() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand($$"""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter) VALUES (1,'k','s','original','d');
            INSERT INTO sys_detail_fault(source_id,input_hash,attempts,last_error)
            SELECT s.id,{{DetailInputs.Hash}},5,'原故障' FROM data_source s;
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var previous = (await client.GetFromJsonAsync<DetailFaultView[]>("/api/detail-faults", ct))!.Single();

        sql.CommandText = $$"""
            UPDATE data_source SET raw='replacement';
            DELETE FROM sys_detail_fault;
            INSERT INTO sys_detail_fault(source_id,input_hash,attempts,last_error)
            SELECT s.id,{{DetailInputs.Hash}},5,'新故障' FROM data_source s;
            """;
        await sql.ExecuteNonQueryAsync(ct);
        using var stale = await client.PostAsync($"/api/detail-faults/{previous.Id}/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        var current = (await client.GetFromJsonAsync<DetailFaultView[]>("/api/detail-faults", ct))!.Single();
        Assert.AreEqual(previous.SourceId, current.SourceId);
        Assert.AreNotEqual(previous.Id, current.Id);
        Assert.AreEqual("新故障", current.LastError);
        using var resumed = await client.PostAsync($"/api/detail-faults/{current.Id}/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.NoContent, resumed.StatusCode);
        Assert.AreEqual(0L, (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.DetailFaults);
    });

    /// <summary>同类型指标刻意取不同值。较新的任务尚无列表报告，不能把它的编号和上一轮的页进度拼成同一份报告。</summary>
    [TestMethod]
    public Task OperationsKeepsQueueCountsAndReportIdentity() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO sys_article_job(kind,status,pending_count,fresh_pending,upgrade_pending,retry_pending)
            VALUES ('incremental','completed',23,13,7,3);
            INSERT INTO channel_category(name,path) VALUES ('巡检','monitor');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'巡检','s','d');
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra) VALUES
                (gen_random_uuid(),'channel_round','{"channel_id":1}','run_failed',
                    '{"completed_pages":4,"failed_page":5,"list_complete":false,"list_stop_reason":"read_error"}'),
                (gen_random_uuid(),'channel_round','{"channel_id":1}','push_failed','{"last_error":"派发失败"}');
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(view);
        Assert.AreEqual(23L, view.Pending);
        Assert.IsNotNull(view.Incremental);
        Assert.AreEqual((13L, 7L, 3L), (view.Incremental.FreshPending, view.Incremental.UpgradePending, view.Incremental.RetryPending));
        var channel = view.Channels.Single();
        Assert.AreEqual(1L, channel.ReportTaskId);
        Assert.AreEqual(4, channel.CompletedPages);
        Assert.AreEqual(5, channel.FailedPage);
        Assert.IsFalse(channel.ListComplete);
        Assert.AreEqual("read_error", channel.ListStopReason);
        Assert.AreEqual(2L, channel.LatestTaskId);
        Assert.AreEqual("push_failed", channel.LatestTaskStatus);
        Assert.AreEqual("派发失败", channel.LatestTaskError);
    });

    /// <summary>旧库先应用系统基线后再开放管理端，重复应用不能清空已有样本。</summary>
    [TestMethod]
    public Task MonitorSchemaUpgrade() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var store = services.GetRequiredService<PostgresSchemaCheck>();
        await using var sql = new NpgsqlCommand("DROP TABLE sys_monitor_sample", db);
        await sql.ExecuteNonQueryAsync(ct);
        var error = await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => store.CheckSchemaAsync(ct));
        StringAssert.Contains(error.InnerException!.Message, "sys_monitor_sample");
        sql.CommandText = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "002_sys_tables.sql"), ct);
        await sql.ExecuteNonQueryAsync(ct);
        await store.CheckSchemaAsync(ct);
        var query = services.GetRequiredService<OperationsQuery>();
        await query.SampleAsync(await query.ReadAsync(ct, preview: false), ct);
        await sql.ExecuteNonQueryAsync(ct);
        Assert.AreEqual(1, (await query.TrendsAsync(false, ct)).Count(point => point.SampledAt.HasValue));
    });

    /// <summary>按库内时钟模拟已结束的一小时内两份样本，避免测试跨整点时改变预期。</summary>
    [TestMethod]
    public Task MonitorHistory()
    {
        var nodes = new FakeNodeDirectory();
        nodes.Add(new NodeSnapshot(Guid.NewGuid(), "crawler", 2, DateTimeOffset.UtcNow));
        nodes.Add(new NodeSnapshot(Guid.NewGuid(), "crawler", 3, DateTimeOffset.UtcNow));
        nodes.Add(new NodeSnapshot(Guid.NewGuid(), "process", 20, DateTimeOffset.UtcNow));
        return WithConsoleAsync(async (client, db, services, ct) =>
        {
            const string path = "/api/operations/trends";
            var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
            Assert.IsNotNull(view);
            CollectionAssert.AreEqual(view.Alerts.ToArray(), view.AlertItems.Select(item => item.Message).ToArray());
            Assert.AreEqual("critical", view.AlertItems.Single(item => item.Key == "heartbeat").Severity);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await client.GetAsync(path + "?window=30d", ct)).StatusCode);
            var empty = await client.GetFromJsonAsync<MonitorPoint[]>(path, ct);
            Assert.AreEqual(288, empty!.Length);
            Assert.IsTrue(empty.All(p => p.SampledAt is null && p.Alerts is null && p.RunningTasks is null));

            await using var sql = new NpgsqlCommand("""
                INSERT INTO sys_monitor_sample VALUES(now()-interval '8 days',now()-interval '8 days',2,2,2,2,2,2);
                SELECT date_trunc('hour',now(),'UTC')-interval '2 hours'
                """, db);
            var start = (DateTime)(await sql.ExecuteScalarAsync(ct))!;
            var query = services.GetRequiredService<OperationsQuery>();
            var sample = await query.ReadAsync(ct, preview: false);
            await query.SampleAsync(sample with { SampledAt = start.AddMinutes(1) }, ct);
            await query.SampleAsync(sample with { SampledAt = start.AddMinutes(4), Pending = 9 }, ct);
            await query.SampleAsync(sample with { SampledAt = start.AddMinutes(11), Pending = 0, QueuedJobs = 7 }, ct);

            var day = await client.GetFromJsonAsync<MonitorPoint[]>(path + "?window=24h", ct);
            Assert.AreEqual(288, day!.Length);
            Assert.AreEqual(TimeSpan.FromMinutes(5 * 287), day[^1].Bucket - day[0].Bucket);
            var first = day.Single(p => p.Bucket == start);
            Assert.AreEqual(start.AddMinutes(1), first.SampledAt);
            Assert.AreEqual(view.Alerts.Count, first.Alerts);
            Assert.AreEqual(2, first.OnlineNodes);
            Assert.AreEqual(5L, first.RunningTasks);
            Assert.IsNull(first.Pending);
            Assert.AreEqual(0L, first.FailedArticles);
            Assert.IsNull(day.Single(p => p.Bucket == start.AddMinutes(5)).SampledAt);
            var week = await client.GetFromJsonAsync<MonitorPoint[]>(path + "?window=7d", ct);
            Assert.AreEqual(168, week!.Length);
            Assert.AreEqual(TimeSpan.FromHours(167), week[^1].Bucket - week[0].Bucket);
            var last = week.Single(p => p.SampledAt.HasValue);
            Assert.AreEqual(start, last.Bucket);
            Assert.AreEqual(start.AddMinutes(11), last.SampledAt);
            Assert.AreEqual(0L, last.Pending);
            Assert.AreEqual(7L, last.QueuedJobs);
            sql.CommandText = "SELECT count(*) FROM sys_monitor_sample";
            Assert.AreEqual(2L, await sql.ExecuteScalarAsync(ct));
        }, services => services.AddSingleton<INodeDirectory>(nodes));
    }

    /// <summary>旧报告截断触顶次数，退避不改等待起点，积压清空和预算恢复后消除对应信号。</summary>
    [TestMethod]
    public Task DiscoveryPressureTracksReportsAndOriginalWait() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('追新','track');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'追新','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,exec_status,create_time,pending_since,retry_queued_at)
            VALUES (1,'a','s','abc','d','success','2020-01-01Z',null,null),
                (1,'b','s','abc','d','pending','2022-01-01Z','2025-01-01Z',null),
                (1,'c','s','abc','d','failed','2023-01-01Z','2024-01-01Z',now()),
                (1,'d','s','abc','d','pending','2024-06-01Z',null,null);
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            SELECT gen_random_uuid(),'channel_round','{"channel_id":1}','success',
                CASE WHEN n=2 THEN '{"discovered":1}'::jsonb
                     ELSE '{"discovered":25,"discovery_limit_hit":true,"unlisted":5,"scan_capped":true}'::jsonb END
            FROM generate_series(1,5) n ORDER BY n;
            """, db);
        await command.ExecuteNonQueryAsync(ct);
        var ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(ops);
        var channel = ops.Channels.Single();
        Assert.AreEqual((5L, true, 3L), (channel.Unlisted, channel.ScanCapped, channel.DiscoveryLimitStreak));
        Assert.AreEqual(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), channel.OldestPendingAt);
        string[] messages = ["5 个新链接未保存", "已达扫描上限", "连续 3 轮达到列表保存上限"];
        foreach (var message in messages)
        {
            Assert.IsTrue(ops.Alerts.Any(a => a.Contains(message, StringComparison.Ordinal)), message);
        }

        command.CommandText = """
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (gen_random_uuid(),'channel_round','{"channel_id":1}','success','{"discovered":1,"discovery_limit_hit":false}');
            UPDATE data_source SET exec_status='success',pending_since=null,retry_queued_at=null WHERE record_key<>'d';
            """;
        await command.ExecuteNonQueryAsync(ct);
        ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(ops);
        channel = ops.Channels.Single();
        Assert.AreEqual((0L, false, 0L), (channel.Unlisted, channel.ScanCapped, channel.DiscoveryLimitStreak));
        Assert.AreEqual(new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc), channel.OldestPendingAt);
        foreach (var message in messages)
        {
            Assert.IsFalse(ops.Alerts.Any(a => a.Contains(message, StringComparison.Ordinal)), message);
        }
        command.CommandText = "UPDATE data_source SET exec_status='success' WHERE record_key='d'";
        await command.ExecuteNonQueryAsync(ct);
        ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNull(ops!.Channels.Single().OldestPendingAt);
    });
}
