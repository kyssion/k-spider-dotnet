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
    /// <summary>旧库先应用系统基线后再开放管理端，重复应用不能清空已有样本。</summary>
    [TestMethod]
    public Task MonitorSchemaUpgrade() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var store = services.GetRequiredService<PostgresOperationsRepository>();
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
}
