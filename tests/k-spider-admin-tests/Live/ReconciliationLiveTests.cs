using KSpider.Admin.Repository.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>跨页期间即使前一行已转终态，也不能跳过同时间戳的剩余任务。</summary>
    [TestMethod]
    public Task StaleReaderContinuesAcrossEqualTimestamps() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,update_time)
            SELECT gen_random_uuid(),'channel_round','{}','run_failed',
                   '2026-01-01 08:00:00.123456+08'::timestamptz + (n / 4) * interval '1 microsecond'
            FROM generate_series(1, 5) AS n
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<ITaskRepository>();
        var cutoff = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var first = await store.FindStaleAsync(cutoff, 2, ct);
        Assert.AreEqual(2L, first[^1].Id);
        await using var complete = new NpgsqlCommand("UPDATE sys_task SET status='success' WHERE id=1", db);
        await complete.ExecuteNonQueryAsync(ct);
        var next = await store.FindStaleAsync(cutoff, 3, ct, (first[^1].UpdateTime, first[^1].Id));
        Assert.AreEqual(3, next.Count);
        Assert.AreEqual(3L, next[0].Id);
        Assert.AreEqual(4L, next[1].Id);
        Assert.AreEqual(5L, next[2].Id);
        Assert.AreEqual(first[^1].UpdateTime.AddTicks(10), next[^1].UpdateTime);
    });

    /// <summary>进度仍在更新的长任务也必须进对账页，到期后原代次无法重派。</summary>
    [TestMethod]
    public Task RuntimeDeadlineIsIndependentOfProgress() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var setup = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra,create_time)
                VALUES (gen_random_uuid(),'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1,"max_runtime_seconds":10}',
                    'running','{"dispatch_token":"first"}',now()-interval '2 minutes');
            """, db);
        await setup.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<ITaskRepository>();
        var now = await store.GetDatabaseUtcNowAsync(ct);
        var expired = (await store.FindStaleAsync(now.AddDays(-1), 10, ct, observedAt: now)).Single();
        Assert.IsFalse(await store.TryRedispatchAsync(expired, Guid.NewGuid(), "second", ct));
        await services.GetRequiredService<KSpider.Admin.Reconciliation.IReconciliationService>().ReconcileStaleTasksAsync(ct);
        Assert.AreEqual("abandoned", (await store.GetAsync(expired.Id, ct))!.Status);
        Assert.IsFalse(await store.TryAbandonAsync(expired, "过期快照", ct));
    });
}
