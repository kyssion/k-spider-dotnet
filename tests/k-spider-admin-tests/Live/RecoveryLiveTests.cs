using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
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
        var store = services.GetRequiredService<PostgresOperationsRepository>();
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
}
