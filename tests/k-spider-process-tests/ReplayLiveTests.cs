using LinqToDB;
using LinqToDB.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>在没有重放保存点的独立事务内模拟恢复失败。不得把保存点错误覆盖到首个拒写上，也不能记罚。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task RollbackKeepsReplayRejectionWhenSavepointMissing() => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, "INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,8)");
        await using var writer = new DataConnection(new DataOptions().UsePostgreSQL(connection));
        await using var transaction = await writer.BeginTransactionAsync();
        var job = await ArticleReplay.LockAsync(writer, default);
        Assert.IsNotNull(job);
        var cause = await Assert.ThrowsExactlyAsync<PostgresException>(
            () => writer.ExecuteAsync<int>("SELECT 1/0", CancellationToken.None));
        var failure = await Assert.ThrowsExactlyAsync<RollbackFailureException>(
            () => job.RecordFailureAsync(writer, null, cause, default));
        Assert.AreSame(cause, failure.InnerException);
        Assert.AreEqual(PostgresErrorCodes.DivisionByZero, cause.SqlState);
        Assert.AreEqual(PostgresErrorCodes.InvalidSavepointSpecification, (failure.RollbackError as PostgresException)?.SqlState);
        await transaction.RollbackAsync();
        Assert.AreEqual(true, await QueryAsync(db, "SELECT storage_failures=0 AND last_id=0 FROM sys_article_job"));
    });

    /// <summary>首批含跳过和内容失败，第二批中途拒写。重启后只重做未提交的一批，空尾批不能刷新推进时间。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task ReplayRetriesOnlyTheUncommittedBatch() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        // 预先加工全部输入，避免失败后独立执行的增量掩盖重放的回滚结果。
        Assert.AreEqual((4, 4, 8L), await store.RunAsync(new BatchOptions(8, 1, 8), default));
        await QueryAsync(db, """
            UPDATE data_detail SET adapter='unknown' WHERE id=3;
            UPDATE processed_article SET title='旧结果' WHERE detail_id>=5;
            ALTER TABLE processed_article ADD CONSTRAINT reject_middle CHECK (detail_id<>6 OR title='旧结果');
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,9)
            """);
        await store.RunCycleAsync(4, default);
        var first = await QueryAsync(db, """
            SELECT last_progress_at FROM sys_article_job WHERE kind='replay' AND status='queued'
              AND last_id=4 AND succeeded=0 AND failed=3 AND skipped=1
            """);
        Assert.IsNotNull(first);
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(4, default));
        Assert.AreEqual(0, error.IsolatedCount);
        Assert.AreEqual(first, await QueryAsync(db, """
            SELECT j.last_progress_at FROM sys_article_job j JOIN data_detail d ON d.id=j.storage_detail_id
            WHERE j.kind='replay' AND j.status='queued' AND j.storage_failures=1 AND j.storage_detail_id=6
              AND j.storage_input_time=d.update_time AND j.next_attempt_at>j.update_time
              AND j.last_id=4 AND j.succeeded=0 AND j.failed=3 AND j.skipped=1
            """));
        Assert.AreEqual(4L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE title='旧结果'"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
        Assert.AreEqual(2L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE kind='incremental'"));

        await QueryAsync(db, """
            ALTER TABLE processed_article DROP CONSTRAINT reject_middle;
            UPDATE sys_article_job SET next_attempt_at=now() WHERE kind='replay'
            """);
        var restarted = new ArticleRepository(connection);
        await restarted.RunCycleAsync(4, default);
        var second = await QueryAsync(db, """
            SELECT last_progress_at FROM sys_article_job WHERE kind='replay' AND status='queued'
              AND last_id=8 AND succeeded=4 AND failed=3 AND skipped=1 AND storage_failures=0
              AND storage_detail_id IS NULL AND storage_input_time IS NULL AND last_error IS NULL AND next_attempt_at IS NULL
            """);
        Assert.IsNotNull(second);
        Assert.AreNotEqual(first, second);
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE title='旧结果'"));
        await restarted.RunCycleAsync(4, default);
        Assert.AreEqual(second, await QueryAsync(db, """
            SELECT last_progress_at FROM sys_article_job WHERE kind='replay' AND status='completed'
              AND last_id=8 AND succeeded=4 AND failed=3 AND skipped=1
            """));
    });

    /// <summary>文章写入后才拒绝进度更新，不能归罪于最后一篇。故障记录也被拒绝时须回滚整笔事务。</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(false)]
    [DataRow(true)]
    public Task RejectedReplayProgressNeverChargesAnArticle(bool rejectFailure) => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        await store.RunAsync(new BatchOptions(8, 1, 8), default);
        await QueryAsync(db, """
            UPDATE processed_article SET title='旧结果' WHERE detail_id=5;
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',5,5);
            ALTER TABLE sys_article_job ADD CONSTRAINT reject_progress CHECK (kind<>'replay' OR last_id=0)
            """);
        if (rejectFailure)
        {
            await QueryAsync(db, "ALTER TABLE sys_article_job ADD CHECK (storage_failures=0)");
        }
        await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(1, default));
        Assert.AreEqual("旧结果", await QueryAsync(db, "SELECT title FROM processed_article WHERE detail_id=5"));
        Assert.AreEqual(rejectFailure ? 0 : 1, await QueryAsync(db, """
            SELECT storage_failures FROM sys_article_job WHERE kind='replay' AND status='queued'
              AND last_id=0 AND last_progress_at IS NULL AND succeeded=0 AND failed=0 AND skipped=0
              AND storage_detail_id IS NULL AND storage_input_time IS NULL
              AND (next_attempt_at IS NULL)=(storage_failures=0) AND (last_error IS NULL)=(storage_failures=0)
            """));
        Assert.AreEqual(1L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE kind='incremental'"));
    });

    /// <summary>延迟触发器在进度和文章都写完后拒绝提交，不能再回到本批保存点补记一次作业故障。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task ReplayCommitFailureLeavesNoProgressOrPenalty() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        await store.RunAsync(new BatchOptions(8, 1, 8), default);
        await QueryAsync(db, """
            UPDATE processed_article SET title='旧结果' WHERE detail_id=5;
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',5,5);
            CREATE FUNCTION reject_commit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION '拒绝提交'; END $$;
            CREATE CONSTRAINT TRIGGER reject_replay AFTER UPDATE ON sys_article_job
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW WHEN (NEW.kind='replay')
                EXECUTE FUNCTION reject_commit()
            """);
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(1, default));
        Assert.AreEqual("P0001", (error.GetBaseException() as Npgsql.PostgresException)?.SqlState);
        Assert.AreEqual(0, error.IsolatedCount);
        Assert.AreEqual(1L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE kind='incremental'"));
        Assert.AreEqual("旧结果", await QueryAsync(db, "SELECT title FROM processed_article WHERE detail_id=5"));
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT last_id=0 AND last_progress_at IS NULL AND succeeded=0 AND storage_failures=0
              AND next_attempt_at IS NULL AND last_error IS NULL FROM sys_article_job WHERE kind='replay'
            """));
        await QueryAsync(db, "DROP TRIGGER reject_replay ON sys_article_job");
        await new ArticleRepository(connection).RunCycleAsync(1, default);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT status='completed' AND last_id=5 AND succeeded=1 AND storage_failures=0
            FROM sys_article_job WHERE kind='replay'
            """));
    });

    /// <summary>重放与增量共用提交入口。增量隔离已经完成但心跳提交失败时，不应向宿主报告已隔离行数。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task IncrementalCommitFailureDoesNotReportRolledBackIsolation() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        await QueryAsync(db, """
            ALTER TABLE processed_article ADD CHECK (detail_id<>5);
            CREATE FUNCTION reject_heartbeat() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION '拒绝心跳提交'; END $$;
            CREATE CONSTRAINT TRIGGER reject_incremental AFTER INSERT ON sys_article_job
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION reject_heartbeat()
            """);
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(8, default));
        Assert.AreEqual("P0001", (error.GetBaseException() as Npgsql.PostgresException)?.SqlState);
        Assert.AreEqual(0, error.IsolatedCount);
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM processed_article"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));

        await QueryAsync(db, "DROP TRIGGER reject_incremental ON sys_article_job");
        var retry = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(8, default));
        Assert.AreEqual(1, retry.IsolatedCount);
        Assert.AreEqual(1, await QueryAsync(db, "SELECT attempts FROM sys_article_fault WHERE detail_id=5"));
        Assert.AreEqual(true, await QueryAsync(db, "SELECT succeeded=3 AND failed=4 FROM sys_article_job"));
    });
}
