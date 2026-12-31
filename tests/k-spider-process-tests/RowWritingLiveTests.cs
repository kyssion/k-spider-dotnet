using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>前四篇正文不可解析，后四篇可解析。各拒写一条，首因、隔离和心跳必须分别核算。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task IncrementalReportsFirstRejectionAndCountsOnlyCommittedOutcomes() => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, """
            CREATE FUNCTION reject_two() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.detail_id=2 THEN RAISE SQLSTATE '22012'; END IF;
                IF NEW.detail_id=7 THEN RAISE SQLSTATE '23514'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER reject_two BEFORE INSERT ON processed_article FOR EACH ROW EXECUTE FUNCTION reject_two()
            """);

        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => new ArticleRepository(connection).RunCycleAsync(8, default));
        Assert.AreEqual(2, error.IsolatedCount);
        Assert.AreEqual("22012", Assert.IsInstanceOfType<PostgresException>(error.InnerException).SqlState);
        Assert.AreEqual("2:增量存储失败（22012）,7:增量存储失败（23514）", await QueryAsync(db, """
            SELECT string_agg(f.detail_id||':'||f.last_error,',' ORDER BY f.detail_id)
            FROM sys_article_fault f JOIN data_detail d ON d.id=f.detail_id
            WHERE f.attempts=1 AND f.input_time=d.update_time AND f.parser_code='stats.zxfb' AND f.parser_version=2
            """));
        Assert.AreEqual("1,3,4,5,6,8", await QueryAsync(db,
            "SELECT string_agg(detail_id::text,',' ORDER BY detail_id) FROM processed_article"));
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT bool_and(CASE WHEN detail_id<=4 THEN status='failed' AND fail_count=1 AND next_retry_at IS NOT NULL
                ELSE status='success' AND fail_count=0 AND next_retry_at IS NULL END) FROM processed_article
            """));
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT succeeded=3 AND failed=3 AND last_id=8 AND pending_count=0 FROM sys_article_job WHERE kind='incremental'
            """));
    });

    /// <summary>最后一行无匹配解析器也要推进到闭区间末端，不能用最后一次写库的编号代替。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task ReplayCompletesAtSkippedLastRow() => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, """
            UPDATE data_detail SET adapter='unknown' WHERE id=6;
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',3,6)
            """);
        await new ArticleRepository(connection).RunCycleAsync(4, default);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT status='completed' AND last_id=6 AND succeeded=1 AND failed=2 AND skipped=1
                AND storage_detail_id IS NULL AND storage_input_time IS NULL
            FROM sys_article_job WHERE kind='replay'
            """));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE detail_id=6"));
    });

    /// <summary>拒绝清理时本行仍在写入范围内。回滚包括前一行，故障版本指向触发清理的详情。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task ReplayCleanupFailureKeepsCurrentInputUntilRollback() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        await store.RunAsync(new BatchOptions(8, 1, 8), default);
        await QueryAsync(db, """
            UPDATE processed_article SET title='旧结果' WHERE detail_id>=5;
            INSERT INTO sys_article_fault(detail_id,input_time,parser_code,parser_version,attempts,last_error)
                SELECT id,update_time,'stats.zxfb',2,5,'历史拒写' FROM data_detail WHERE id=6;
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',5,8);
            CREATE FUNCTION deny_clear() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE SQLSTATE '23514'; END $$;
            CREATE TRIGGER deny_clear BEFORE DELETE ON sys_article_fault FOR EACH ROW EXECUTE FUNCTION deny_clear()
            """);

        var failure = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(4, default));
        Assert.AreEqual(0, failure.IsolatedCount);
        Assert.AreEqual("23514", Assert.IsInstanceOfType<PostgresException>(failure.InnerException).SqlState);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT j.storage_detail_id=6 AND j.storage_input_time=d.update_time AND j.storage_failures=1
                AND j.last_id=0 AND j.succeeded=0 AND j.failed=0 AND j.next_attempt_at IS NOT NULL
            FROM sys_article_job j JOIN data_detail d ON d.id=j.storage_detail_id WHERE j.kind='replay'
            """));
        Assert.AreEqual(4L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE title='旧结果'"));
        Assert.AreEqual(5, await QueryAsync(db, "SELECT attempts FROM sys_article_fault WHERE detail_id=6"));

        await QueryAsync(db, """
            DROP TRIGGER deny_clear ON sys_article_fault;
            UPDATE sys_article_job SET next_attempt_at=now() WHERE kind='replay'
            """);
        await store.RunCycleAsync(4, default);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT status='completed' AND last_id=8 AND succeeded=4 AND storage_failures=0
                AND storage_detail_id IS NULL AND storage_input_time IS NULL FROM sys_article_job WHERE kind='replay'
            """));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
    });
}
