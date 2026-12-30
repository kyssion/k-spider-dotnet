using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>文章写入中途仅断开当前事务连接。不能把失联当成已提交的内容失败或行隔离。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task RollbackKeepsArticleDisconnect() => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, """
            CREATE FUNCTION disconnect_writer() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_terminate_backend(pg_backend_pid()); RETURN NEW; END $$;
            CREATE TRIGGER disconnect BEFORE INSERT ON processed_article FOR EACH ROW
              WHEN (NEW.detail_id=2) EXECUTE FUNCTION disconnect_writer()
            """);
        var store = new ArticleRepository(connection);
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(8, default));
        Assert.AreEqual(PostgresErrorCodes.AdminShutdown, (error.GetBaseException() as PostgresException)?.SqlState);
        Assert.IsInstanceOfType<RollbackFailureException>(error.InnerException);
        Assert.AreEqual(0, error.IsolatedCount);
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM processed_article"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job"));
    });

    /// <summary>原文时间不变且两种解析器的版本相同，也必须按地址中的主机识别错配。换版与到期重试不能互相遮挡。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task CurrentScanStillUsesHostAndRetryTime() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        await store.RunAsync(new BatchOptions(8, 1, 8), default);
        await QueryAsync(db, """
            UPDATE processed_article SET parser_code='ths.today' WHERE detail_id IN (5,6);
            UPDATE processed_article SET next_retry_at=now()-interval '1 day' WHERE detail_id=1;
            UPDATE data_detail SET fetch_url=fetch_url||'?v=2' WHERE id=7;
            UPDATE data_detail SET fetch_url='https://www.stats.gov.cn.invalid/article' WHERE id=8
            """);
        await store.RunCycleAsync(1, default);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT succeeded=1 AND fresh_pending=0 AND retry_pending=1 AND upgrade_pending=2 AND pending_count=3
            FROM sys_article_job ORDER BY id DESC LIMIT 1
            """));
        Assert.AreEqual(true, await QueryAsync(db, "SELECT source_url LIKE '%?v=2' FROM processed_article WHERE detail_id=7"));
        await store.RunCycleAsync(8, default);
        Assert.AreEqual(2L, await QueryAsync(db, """
            SELECT count(*) FROM processed_article WHERE detail_id IN (5,6) AND status='success' AND parser_code='stats.zxfb'
            """));
        Assert.AreEqual(2, await QueryAsync(db, "SELECT fail_count FROM processed_article WHERE detail_id=1"));
        Assert.AreEqual(3L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE fail_count=1"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT pending_count FROM sys_article_job ORDER BY id DESC LIMIT 1"));
    });

    /// <summary>候选已锁定后提交一份时间更早的详情。心跳必须复核提交前的新快照，不能从候选总量扣除本批。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task HeartbeatSeesCommitDuringArticleWrite() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var late = await db.BeginTransactionAsync(stop.Token);
        // SHARE 允许候选扫描和行锁，只拦住第一条文章写入。等待真实锁冲突，避免依赖固定延时。
        await QueryAsync(db, """
            LOCK TABLE processed_article IN SHARE MODE;
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,update_time)
            SELECT channel_id,source_id,'late',fetch_url,adapter,raw,now()-interval '1 day' FROM data_detail WHERE id=5
            """);
        var cycle = store.RunCycleAsync(8, stop.Token);
        try
        {
            while (!cycle.IsCompleted)
            {
                await QueryAsync(db, "SELECT pg_stat_clear_snapshot()");
                if (await QueryAsync(db, """
                    SELECT EXISTS (SELECT FROM pg_stat_activity WHERE application_name=current_schema()
                        AND wait_event_type='Lock' AND pg_backend_pid()=ANY(pg_blocking_pids(pid)))
                    """) is true)
                {
                    break;
                }
                await Task.Delay(10, stop.Token);
            }
            Assert.IsFalse(cycle.IsCompleted, "首批必须等到迟提交事务释放文章表锁");
            await late.CommitAsync(stop.Token);
        }
        finally
        {
            await cycle;
        }
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT succeeded=4 AND failed=4 AND pending_count=1 AND fresh_pending=1
                AND oldest_ready_at=(SELECT update_time FROM data_detail WHERE record_key='late')
            FROM sys_article_job WHERE kind='incremental'
            """));
        await store.RunCycleAsync(1, stop.Token);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT succeeded=1 AND pending_count=0 FROM sys_article_job ORDER BY id DESC LIMIT 1
            """));
    });

    /// <summary>故障表拒绝清理属于存储错误。即使 SQLSTATE 与文章拒写相同，也须撤销整批和心跳。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task CleanupErrorDoesNotBecomeArticleRejection() => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, """
            INSERT INTO sys_article_fault(detail_id,input_time,parser_code,parser_version,attempts,last_error,next_attempt_at)
            SELECT id,update_time,'stats.zxfb',2,1,'旧错误',now()-interval '1 day' FROM data_detail WHERE id=6;
            CREATE FUNCTION reject_cleanup() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION '模拟故障记录清理失败'; END $$;
            CREATE TRIGGER reject_cleanup BEFORE DELETE ON sys_article_fault FOR EACH ROW EXECUTE FUNCTION reject_cleanup()
            """);
        var store = new ArticleRepository(connection);
        var failure = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(8, default));
        Assert.AreEqual("P0001", (failure.GetBaseException() as PostgresException)?.SqlState);
        Assert.AreEqual(0, failure.IsolatedCount);
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM processed_article"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job"));
        Assert.AreEqual(1, await QueryAsync(db, "SELECT attempts FROM sys_article_fault WHERE detail_id=6"));
        await QueryAsync(db, "DROP TRIGGER reject_cleanup ON sys_article_fault");
        await store.RunCycleAsync(8, default);
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
        Assert.AreEqual(true, await QueryAsync(db, "SELECT succeeded=4 AND failed=4 AND pending_count=0 FROM sys_article_job"));
    });

    /// <summary>同一更新时间也可能换链接或换解析器。读取最新一页不能漏掉早于既有结果的迟提交。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task ScanRechecksSourceVersionAndLateCommit() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        await store.RunAsync(new BatchOptions(8, 1, 8), default);
        await QueryAsync(db, """
            UPDATE data_detail SET fetch_url=fetch_url||'corrected' WHERE id=5;
            UPDATE processed_article SET parser_code='other' WHERE detail_id=6;
            UPDATE data_detail SET exec_status='failed' WHERE id=7;
            UPDATE data_detail SET adapter='unknown' WHERE id=8
            """);
        await using var late = await db.BeginTransactionAsync();
        await QueryAsync(db, """
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,update_time)
            SELECT channel_id,source_id,'late',fetch_url,adapter,raw,now()-interval '7 days' FROM data_detail WHERE id=5
            """);
        await store.RunCycleAsync(1, default);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT fresh_pending=0 AND upgrade_pending=1 AND retry_pending=0 AND pending_count=1
            FROM sys_article_job ORDER BY id DESC LIMIT 1
            """));
        Assert.AreEqual(true, await QueryAsync(db, "SELECT source_url LIKE '%corrected' FROM processed_article WHERE detail_id=5"));
        await late.CommitAsync();
        await store.RunCycleAsync(8, default);
        Assert.AreEqual(2L, await QueryAsync(db, """
            SELECT count(*) FROM processed_article a JOIN data_detail d ON a.detail_id=d.id
            WHERE (d.id=6 OR d.record_key='late') AND a.parser_code='stats.zxfb'
                AND a.status='success' AND a.source_url=d.fetch_url AND a.input_update_time=d.update_time
            """));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT pending_count FROM sys_article_job ORDER BY id DESC LIMIT 1"));
        Assert.AreEqual(4L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE status='failed' AND fail_count=1"));
    });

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
