using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>缩短客户端期限重现队首超时，另一作业必须在锁仍未释放时完成。重启后从原处续做。</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(1, "")]
    [DataRow(8, "-c lock_timeout=250ms")]
    public Task ReplayLockYieldsWithoutSkipping(int seconds, string options) => WithQueueAsync(async (db, connection) =>
    {
        var settings = new NpgsqlConnectionStringBuilder(connection) { CommandTimeout = seconds, Options = options };
        var store = new ArticleRepository(settings.ConnectionString);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await QueryAsync(db, """
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,1),('replay','queued',8,8)
            """);
        await using var block = await db.BeginTransactionAsync(stop.Token);
        await QueryAsync(db, "SELECT id FROM data_detail WHERE id=1 FOR UPDATE");
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(1, stop.Token));
        Assert.AreEqual("55P03", (error.GetBaseException() as PostgresException)?.SqlState);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT last_id=0 AND last_progress_at IS NULL AND storage_failures=1 AND status='queued'
                AND next_attempt_at>now() AND last_error LIKE '%55P03%' FROM sys_article_job WHERE id=1
            """));
        await store.RunCycleAsync(1, stop.Token);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT status='completed' AND succeeded=1 AND last_id=8 AND last_progress_at IS NOT NULL
            FROM sys_article_job WHERE id=2
            """));
        Assert.AreEqual(2L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE kind='incremental'"));
        await block.CommitAsync(stop.Token);
        await QueryAsync(db, "UPDATE sys_article_job SET next_attempt_at=now() WHERE id=1");
        await new ArticleRepository(connection).RunCycleAsync(1, stop.Token);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT status='completed' AND failed=1 AND last_id=1 AND storage_failures=0 AND last_progress_at IS NOT NULL
            FROM sys_article_job WHERE id=1
            """));
        Assert.AreEqual(1, await QueryAsync(db, "SELECT fail_count FROM processed_article WHERE detail_id=1"));
    });

    /// <summary>等待后续详情时主动取消，不能用服务器超时分支记罚或越过尚未提交的详情。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task CancelReplayPreservesProgress() => WithQueueAsync(async (db, connection) =>
    {
        await QueryAsync(db, "INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,3)");
        var store = new ArticleRepository(connection);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await store.RunCycleAsync(1, stop.Token);
        var progress = await QueryAsync(db, "SELECT last_progress_at FROM sys_article_job WHERE id=1");
        Assert.IsNotNull(progress);
        await using var block = await db.BeginTransactionAsync(stop.Token);
        await QueryAsync(db, "SELECT id FROM data_detail WHERE id=3 FOR UPDATE");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        var cycle = store.RunCycleAsync(2, cancel.Token);
        while (!cycle.IsCompleted)
        {
            await QueryAsync(db, "SELECT pg_stat_clear_snapshot()");
            if (await QueryAsync(db, """
                SELECT EXISTS(SELECT FROM pg_stat_activity WHERE application_name=current_schema() AND wait_event_type='Lock')
                """) is true)
            {
                await cancel.CancelAsync();
                break;
            }
            await Task.Delay(10, stop.Token);
        }
        await Assert.ThrowsAsync<OperationCanceledException>(() => cycle);
        await block.CommitAsync(stop.Token);
        Assert.AreEqual(progress, await QueryAsync(db, """
            SELECT last_progress_at FROM sys_article_job WHERE id=1 AND last_id=1 AND storage_failures=0 AND failed=1
            """));
        await store.RunCycleAsync(2, stop.Token);
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT last_id=3 AND status='completed' AND failed=3 FROM sys_article_job WHERE id=1
            """));
    });
}
