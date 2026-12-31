using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>首个约束错误与随后补记故障使用不同 SQLSTATE。未经提交，不能推进作业或报告隔离成功。</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(false)]
    [DataRow(true)]
    public Task ArticleRejectionSurvivesFailedRecovery(bool replay) => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        if (replay)
        {
            // 先完成增量所需数据，确保重放回滚后独立增量不会再次写入同一篇文章。
            Assert.AreEqual((4, 4, 8L), await store.RunAsync(new BatchOptions(8, 1, 8), default));
            await QueryAsync(db, """
                UPDATE processed_article SET title='保留旧稿' WHERE detail_id=5;
                INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',5,5)
                """);
        }

        await QueryAsync(db, """
            ALTER TABLE processed_article ADD CONSTRAINT reject_article CHECK (detail_id<>5 OR title='保留旧稿');
            CREATE FUNCTION reject_record() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE SQLSTATE '22012' USING MESSAGE='登记失败消息不可输出'; END $$
            """);
        await QueryAsync(db, replay
            ? "CREATE TRIGGER reject_record BEFORE UPDATE ON sys_article_job FOR EACH ROW WHEN (NEW.storage_failures>0) EXECUTE FUNCTION reject_record()"
            : "CREATE TRIGGER reject_record BEFORE INSERT ON sys_article_fault FOR EACH ROW EXECUTE FUNCTION reject_record()");

        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(8, default));
        Assert.AreEqual(0, error.IsolatedCount);
        Assert.AreEqual("23514", (error.GetBaseException() as PostgresException)?.SqlState);
        var failure = Assert.IsInstanceOfType<FailureRecordingException>(error.InnerException);
        var recording = Assert.IsInstanceOfType<PostgresException>(failure.RecordingError);
        Assert.AreEqual("22012", recording.SqlState);
        Assert.DoesNotContain(recording.MessageText, error.ToString());
        Assert.DoesNotContain(error.GetBaseException().Message, error.ToString());
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
        Assert.AreEqual(replay ? 1L : 0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE kind='incremental'"));
        if (replay)
        {
            Assert.AreEqual("保留旧稿", await QueryAsync(db, "SELECT title FROM processed_article WHERE detail_id=5"));
            Assert.AreEqual(true, await QueryAsync(db, """
                SELECT status='queued' AND last_id=0 AND storage_failures=0 AND next_attempt_at IS NULL
                FROM sys_article_job WHERE kind='replay'
                """));
        }
        else
        {
            Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM processed_article"));
        }

        // 只撤销第二处故障。下一次重试仍要识别为首次拒写，不能双倍计罚。
        await QueryAsync(db, replay ? "DROP TRIGGER reject_record ON sys_article_job" : "DROP TRIGGER reject_record ON sys_article_fault");
        var retry = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(8, default));
        Assert.AreEqual(replay ? 0 : 1, retry.IsolatedCount);
        Assert.AreEqual(1, await QueryAsync(db, replay
            ? "SELECT storage_failures FROM sys_article_job WHERE kind='replay'"
            : "SELECT attempts FROM sys_article_fault WHERE detail_id=5"));
    });
}
