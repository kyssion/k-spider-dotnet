using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>仅阻塞一次附带清理。两轮健康结果与心跳必须可见，释放锁后完成补偿。</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(true)]
    [DataRow(false)]
    public Task CleanupNeverRollsBackHealthyRows(bool fault) => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, "DELETE FROM data_detail WHERE id<5");
        await QueryAsync(db, fault ? """
            INSERT INTO sys_article_fault(detail_id,input_time,parser_code,parser_version,attempts,last_error,next_attempt_at)
            SELECT id,update_time,'stats.zxfb',2,1,'测试',now()-interval '2 minutes' FROM data_detail WHERE id=5
            """ : """
            INSERT INTO sys_article_job(kind,status,pending_count,update_time)
            SELECT 'incremental','completed',0,now()-n*interval '1 minute' FROM generate_series(1,100) n
            """);
        var store = new ArticleRepository(new NpgsqlConnectionStringBuilder(connection) { CommandTimeout = 2 }.ConnectionString);
        await using var hold = await db.BeginTransactionAsync();
        await QueryAsync(db, fault ? "SELECT id FROM sys_article_fault FOR UPDATE" : "SELECT id FROM sys_article_job WHERE id=100 FOR UPDATE");
        for (var i = 1; i <= 2; i++)
        {
            await store.RunCycleAsync(8, default);
            Assert.AreEqual(fault ? 3L : 4L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE status='success'"));
            Assert.AreEqual((long)i, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE fresh_pending IS NOT NULL"));
            Assert.AreEqual(fault ? 1L : 0L, await QueryAsync(db, "SELECT pending_count FROM sys_article_job ORDER BY id DESC LIMIT 1"));
        }
        await hold.CommitAsync();
        await store.RunCycleAsync(8, default);
        Assert.AreEqual(4L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE status='success'"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
        Assert.AreEqual(fault ? 3L : 100L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job"));
    });

    /// <summary>两个换版候选早于新稿，按编号排序会错误吞掉首批。单条批量每次都重新创建仓储。</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(1)]
    [DataRow(3)]
    public Task ThreeLanesShareWorkAcrossRestarts(int limit) => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, "DELETE FROM data_detail WHERE id IN (3,4)");
        await new ArticleRepository(connection).RunAsync(new BatchOptions(8, 1, 6), default);
        await QueryAsync(db, """
            UPDATE processed_article SET parser_version=1 WHERE detail_id>=5;
            UPDATE processed_article SET next_retry_at=now()-interval '2 minutes' WHERE status='failed'
            """);
        for (var pass = 0; pass < 3 / limit; pass++)
        {
            await new ArticleRepository(connection).RunCycleAsync(limit, default);
            Assert.AreEqual(1L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE detail_id>=7 AND status='success'"));
        }
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT fresh_pending=1 AND retry_pending=1 AND upgrade_pending=1 AND pending_count=3
                AND oldest_ready_at<now()-interval '1 minute' AND upgrade_since IS NOT NULL AND last_success_at IS NOT NULL
            FROM sys_article_job ORDER BY id DESC LIMIT 1
            """));
        await new ArticleRepository(connection).RunCycleAsync(8, default);
        var progress = await QueryAsync(db, "SELECT last_success_at FROM sys_article_job ORDER BY id DESC LIMIT 1");
        await new ArticleRepository(connection).RunCycleAsync(8, default);
        Assert.AreEqual(progress, await QueryAsync(db, "SELECT last_success_at FROM sys_article_job ORDER BY id DESC LIMIT 1"));
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT upgrade_since IS NULL AND oldest_ready_at IS NULL AND pending_count=0
            FROM sys_article_job ORDER BY id DESC LIMIT 1
            """));
    });
}
