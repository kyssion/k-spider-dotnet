using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>重放退避已提交后，在增量心跳写入前停机。增量正文和隔离须一起撤销。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task CycleCancellationDuringHeartbeatLeavesReplayBackoff() => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, """
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',5,5);
            ALTER TABLE processed_article ADD CHECK (detail_id NOT IN (5,6));
            CREATE FUNCTION block_heartbeat() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_advisory_xact_lock(current_schema()::regnamespace::oid::bigint);
                RETURN NEW;
            END $$;
            CREATE TRIGGER block_heartbeat BEFORE INSERT ON sys_article_job FOR EACH ROW
              WHEN (NEW.kind='incremental') EXECUTE FUNCTION block_heartbeat()
            """);
        var store = new ArticleRepository(connection);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await using var block = await db.BeginTransactionAsync(timeout.Token);
        await QueryAsync(db, "SELECT pg_advisory_xact_lock(current_schema()::regnamespace::oid::bigint)");
        var cycle = store.RunCycleAsync(8, cancel.Token);
        // 独占本例 schema 的锁。观察到真实阻塞再取消，不能依赖固定延时猜测事务进度。
        while (!cycle.IsCompleted && await QueryAsync(db, """
            SELECT EXISTS(SELECT FROM pg_stat_activity WHERE application_name=current_schema()
                AND pg_backend_pid()=ANY(pg_blocking_pids(pid)))
            """) is false)
        {
            await QueryAsync(db, "SELECT pg_stat_clear_snapshot()");
            await Task.Delay(10, timeout.Token);
        }
        await cancel.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cycle);
        await block.CommitAsync(timeout.Token);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT last_id=0 AND storage_failures=1 AND storage_detail_id=5 AND next_attempt_at>update_time
            FROM sys_article_job WHERE kind='replay'
            """));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE kind='incremental'"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM processed_article"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
    });

    /// <summary>重放第 5 条、增量第 6 条和心跳提交使用不同错误码，区分独立提交、已隔离与全批回滚。</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(false, false, false)]
    [DataRow(true, false, false)]
    [DataRow(false, true, false)]
    [DataRow(true, true, false)]
    [DataRow(false, true, true)]
    [DataRow(true, true, true)]
    public Task CyclePreservesBothBatchResults(bool replayRejected, bool rowRejected, bool heartbeatRejected) =>
        WithQueueAsync(async (db, connection) =>
        {
            await QueryAsync(db, "INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',5,5)");
            if (replayRejected)
            {
                await QueryAsync(db, "ALTER TABLE processed_article ADD CHECK (detail_id<>5)");
            }
            if (rowRejected)
            {
                await QueryAsync(db, """
                    CREATE FUNCTION reject_six() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN RAISE EXCEPTION '拒写载荷不可输出'; END $$;
                    CREATE TRIGGER reject_six BEFORE INSERT ON processed_article
                      FOR EACH ROW WHEN (NEW.detail_id=6) EXECUTE FUNCTION reject_six()
                    """);
            }
            if (heartbeatRejected)
            {
                await QueryAsync(db, """
                    CREATE FUNCTION reject_heartbeat() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN RAISE SQLSTATE '22012'; END $$;
                    CREATE CONSTRAINT TRIGGER reject_heartbeat AFTER INSERT ON sys_article_job
                      DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION reject_heartbeat()
                    """);
            }

            var store = new ArticleRepository(connection);
            KDbException? failure = null;
            if (replayRejected || rowRejected || heartbeatRejected)
            {
                failure = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(8, default));
            }
            else
            {
                await store.RunCycleAsync(8, default);
            }

            // 增量只能看到已提交的重放结果。退避中的同版输入不能交给增量再罚一次。
            Assert.AreEqual(true, await QueryAsync(db, replayRejected ? """
                SELECT status='queued' AND last_id=0 AND last_progress_at IS NULL AND succeeded=0 AND failed=0
                    AND storage_failures=1 AND storage_detail_id=5 AND next_attempt_at>update_time AND last_error LIKE '%23514%'
                FROM sys_article_job WHERE kind='replay'
                """ : """
                SELECT status='completed' AND last_id=5 AND last_progress_at IS NOT NULL AND succeeded=1 AND failed=0
                    AND storage_failures=0 AND storage_detail_id IS NULL AND next_attempt_at IS NULL AND last_error IS NULL
                FROM sys_article_job WHERE kind='replay'
                """));
            Assert.AreEqual(replayRejected ? 0L : 1L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE detail_id=5"));
            var isolated = rowRejected && !heartbeatRejected ? 1 : 0;
            Assert.AreEqual((long)isolated, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
            if (isolated != 0)
            {
                Assert.AreEqual(true, await QueryAsync(db, """
                    SELECT detail_id=6 AND attempts=1 AND next_attempt_at>update_time AND last_error LIKE '%P0001%'
                    FROM sys_article_fault
                    """));
            }
            Assert.AreEqual(heartbeatRejected ? 0L : 1L, await QueryAsync(db,
                "SELECT count(*) FROM sys_article_job WHERE kind='incremental'"));
            Assert.AreEqual(heartbeatRejected ? 0L : 4L, await QueryAsync(db,
                "SELECT count(*) FROM processed_article WHERE status='failed' AND fail_count=1"));
            Assert.AreEqual(heartbeatRejected ? 0L : 3L - isolated, await QueryAsync(db,
                "SELECT count(*) FROM processed_article WHERE detail_id>5 AND status='success'"));
            if (!heartbeatRejected)
            {
                Assert.AreEqual(3L - isolated, await QueryAsync(db, """
                    SELECT succeeded FROM sys_article_job WHERE kind='incremental' AND last_id=8 AND failed=4 AND pending_count=0
                    """));
            }
            if (failure is not null)
            {
                Assert.AreEqual(isolated, failure.IsolatedCount);
                var expected = replayRejected ? "23514" : heartbeatRejected ? "22012" : "P0001";
                Assert.AreEqual(expected, (failure.GetBaseException() as PostgresException)?.SqlState);
                var message = ArticleCycle.Describe(failure);
                Assert.DoesNotContain("拒写载荷", message);
                Assert.AreEqual(isolated != 0, message.Contains("已提交，隔离 1 条", StringComparison.Ordinal));
                if (replayRejected && (rowRejected || heartbeatRejected))
                {
                    Assert.IsNotNull(failure.IncrementalFailure);
                    var secondary = failure.IncrementalFailure.GetBaseException() as PostgresException;
                    Assert.AreEqual(heartbeatRejected ? "22012" : "P0001", secondary?.SqlState);
                    Assert.Contains("本轮重放存储失败", message);
                    Assert.Contains(heartbeatRejected ? "本轮增量存储失败" : "本轮增量已提交", message);
                }
                else
                {
                    Assert.IsNull(failure.IncrementalFailure);
                }
            }
        });
}
