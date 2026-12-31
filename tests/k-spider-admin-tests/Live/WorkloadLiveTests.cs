using System.Net.Http.Json;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>调度负载只在本例宿主中构造，定时任务与人工请求竞争同一份库内配额。</summary>
public sealed partial class ConsoleLiveTests
{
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
            // 第二次扫描重新读到旧心跳，首批已在途的两个渠道除外，剩余渠道应被库内容量检查拦下。
            await loop.ScanAsync(ct);
            var snapshot = await services.GetRequiredService<OperationsQuery>().ReadAsync(ct);
            Assert.AreEqual(reported == 0 ? 98 : 100, snapshot.AlertItems.Count(a => a.Code == "schedule" && a.Message.Contains("满载", StringComparison.Ordinal)));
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

    /// <summary>真实调度结果按渠道告警，手动失败、关闭计划和在途互斥均不得伪造等待。</summary>
    [TestMethod]
    public async Task ScheduleWaitTracksReasonUntilAssigned()
    {
        var online = new FakeNodeDirectory();
        var dispatcher = new FakeNodeDispatcher();
        var node = HistoryNode(Guid.NewGuid(), "example.invalid");
        await WithConsoleAsync(async (client, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('调度','wait');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule) VALUES
                  (1,'到期','stats.zxfb.list','stats.zxfb.detail','{"enabled":true,"interval_seconds":60}'),
                  (1,'未启用','stats.zxfb.list','stats.zxfb.detail','{}')
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            var loop = services.GetRequiredService<SchedulerLoop>();
            var logger = new AlertLog();
            using var monitor = new OperationsMonitor(services.GetRequiredService<OperationsQuery>(),
                services.GetRequiredService<IOptions<MonitoringOptions>>(), logger);
            async Task CheckAsync(string? reason)
            {
                var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
                Assert.IsNotNull(view);
                CollectionAssert.AreEqual(view.Alerts.ToArray(), view.AlertItems.Select(a => a.Message).ToArray());
                var waits = view.AlertItems.Where(a => a.Code == "schedule").ToArray();
                monitor.Publish(waits.ToDictionary(a => a.Key, a => a.Message));
                if (reason is null)
                {
                    Assert.IsEmpty(waits);
                    return;
                }
                Assert.HasCount(1, waits);
                Assert.AreEqual("schedule:1", waits[0].Key);
                Assert.AreEqual(1L, waits[0].ChannelId);
                Assert.AreEqual("warning", waits[0].Severity);
                StringAssert.Contains(waits[0].Message, reason);
            }

            Assert.IsNull((await loop.RunChannelAsync(2, ct)).TaskId);
            await CheckAsync(null);
            await loop.ScanAsync(ct);
            await CheckAsync("无在线");
            await loop.ScanAsync(ct);
            await CheckAsync("无在线");
            Assert.HasCount(1, logger.Events);
            online.Add(node with { AllowedHosts = new HashSet<string> { "example.invalid" } });
            await loop.ScanAsync(ct);
            await CheckAsync("能力不符");
            online.Add(node with { RunningTasks = 100 });
            await loop.ScanAsync(ct);
            await CheckAsync("满载");
            sql.CommandText = "SELECT count(*) FROM sys_channel_schedule";
            Assert.AreEqual(0L, await sql.ExecuteScalarAsync(ct));
            Assert.IsEmpty(dispatcher.Dispatches);
            online.Add(node);
            await loop.ScanAsync(ct);
            await loop.ScanAsync(ct);
            await CheckAsync(null);
            Assert.HasCount(1, dispatcher.Dispatches);
            Assert.AreEqual(1L, await sql.ExecuteScalarAsync(ct));
            CollectionAssert.AreEqual(new List<int> { 1401, 1401, 1401, 1402 }, logger.Events);
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(dispatcher);
        });
    }
}
