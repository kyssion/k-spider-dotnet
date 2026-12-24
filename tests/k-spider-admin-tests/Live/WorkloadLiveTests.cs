using System.Net.Http.Json;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    private static readonly int[] IncidentSizes = [1, 2, 1];

    private sealed class AlertLog : ILogger<OperationsMonitor>
    {
        internal List<int> Events { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Events.Add(eventId.Id);
    }

    /// <summary>少量老文章也要提示。阻塞从一条变成两条后回落，真正清零时才允许记录恢复。</summary>
    [TestMethod]
    public Task AgeAndAlertIdentity() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var sql = new NpgsqlCommand("INSERT INTO sys_article_job(kind,status,pending_count) VALUES('incremental','completed',2)", db);
        await sql.ExecuteNonQueryAsync(ct);
        Assert.IsNull((await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.Incremental);
        sql.CommandText = """
            UPDATE sys_article_job SET fresh_pending=1,upgrade_pending=1,retry_pending=0,
                oldest_ready_at=now()-interval '2 days',upgrade_since=now(),last_success_at=now()-interval '1 day'
            """;
        await sql.ExecuteNonQueryAsync(ct);
        var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsTrue(view!.Alerts.Any(x => x.Contains("文章积压", StringComparison.Ordinal)));
        Assert.AreEqual(1L, view.Incremental!.UpgradePending);
        Assert.IsTrue(view.Incremental.LastSuccessAt < view.LastCycleAt);
        var logger = new AlertLog();
        using var monitor = new OperationsMonitor(services.GetRequiredService<OperationsQuery>(),
            services.GetRequiredService<IOptions<MonitoringOptions>>(), logger);
        foreach (var count in IncidentSizes)
        {
            monitor.Publish(new Dictionary<string, string> { ["fault"] = $"增量写入受阻 {count} 条" });
            Assert.AreEqual(1, logger.Events.Count);
        }
        monitor.Publish(new Dictionary<string, string>());
        Assert.AreEqual(2, logger.Events.Count);
        Assert.AreEqual(1401, logger.Events[0]);
        Assert.AreEqual(1402, logger.Events[1]);
    });

    /// <summary>多个渠道与手动执行同时争抢最后一个空位。旧心跳显示空闲也必须遵守库内配额。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(100)]
    public async Task CapacityIsShared(int reported)
    {
        var online = new FakeNodeDirectory();
        var node = HistoryNode(Guid.NewGuid(), "example.invalid") with { RunningTasks = reported };
        online.Add(node);
        await WithConsoleAsync(async (_, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('调度','load');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule)
                SELECT 1,'调度'||n,'stats.zxfb.list','stats.zxfb.detail','{"enabled":true,"interval_seconds":60}'
                FROM generate_series(1,100) n;
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            var loop = services.GetRequiredService<SchedulerLoop>();
            await loop.ScanAsync(ct);
            sql.CommandText = "SELECT count(*) FROM sys_task WHERE status='pushed'";
            Assert.AreEqual(reported == 0 ? 2L : 0L, await sql.ExecuteScalarAsync(ct));
            Assert.IsNull((await loop.RunChannelAsync(99, ct)).TaskId);
            sql.CommandText = "SELECT count(*) FROM sys_channel_schedule";
            Assert.AreEqual(reported == 0 ? 2L : 0L, await sql.ExecuteScalarAsync(ct));
            if (reported > 0)
            {
                return;
            }
            sql.CommandText = "UPDATE sys_task SET status='run_failed' WHERE id=1";
            await sql.ExecuteNonQueryAsync(ct);
            var created = await Task.WhenAll(loop.RunChannelAsync(98, ct), loop.RunChannelAsync(99, ct));
            Assert.AreEqual(1, created.Count(x => x.TaskId.HasValue));
            var tasks = services.GetRequiredService<ITaskRepository>();
            var original = (await tasks.GetAsync(1, ct))!;
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, node.NodeId, "blocked", ct));
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, node.NodeId, "manual", ct, manual: true));
            Assert.AreEqual(original.ExtraJson, (await tasks.GetAsync(1, ct))!.ExtraJson);
            sql.CommandText = "UPDATE sys_task SET status='success' WHERE id=2";
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsTrue(await tasks.TryRedispatchAsync(original, node.NodeId, "free", ct));

            // 首选节点心跳仍称空闲，数据库拒绝后必须尝试另一个有空位的兼容节点。
            sql.CommandText = "UPDATE sys_task SET status='run_failed' WHERE id=3";
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsNotNull((await loop.RunChannelAsync(100, ct)).TaskId);
            var spare = node with { NodeId = Guid.NewGuid(), RunningTasks = 1 };
            online.Add(spare);
            var retry = services.GetRequiredService<TaskRetryService>();
            Assert.AreEqual(RetryOutcome.Dispatched, await retry.RetryAsync(3, ct));
            Assert.AreEqual(spare.NodeId, (await tasks.GetAsync(3, ct))!.NodeId);
        }, services =>
        {
            services.Configure<SchedulerOptions>(o => o.MaxInFlightPerNode = 2);
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(new FakeNodeDispatcher());
        });
    }
}
