using LinqToDB;
using LinqToDB.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>使用与管理端相同的输入。按原始编号独立给出期望，避免用生产版本表生成预期结果。</summary>
    private static Task WithMatrixAsync(Func<NpgsqlConnection, DataConnection, Task> verify) =>
        WithQueueDatabaseAsync(async (db, connection) =>
        {
            await QueryAsync(db, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArticleQueueMatrix.sql")));
            await using var worker = new DataConnection(new DataOptions().UsePostgreSQL(connection));
            await verify(db, worker);
        });

    /// <summary>无区间独立命令使用完整判定。扣除增量专属的存储隔离和重放阻塞后，逐行与预筛、锁后复核比较。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task QueueMatrixMatchesFullSelectionAndHeartbeat() => WithMatrixAsync(async (db, worker) =>
    {
        var options = new BatchOptions(30, null, null);
        await using var transaction = await worker.BeginTransactionAsync();
        // 使用同一事务的 now() 固定到期边界。预筛只允许提前排除同版成功和仍在退避的结果。
        await worker.ExecuteAsync("UPDATE processed_article SET next_retry_at=now() WHERE detail_id=6", CancellationToken.None);
        var excluded = await worker.QueryToListAsync(row => row.GetInt64(0), $"""
            SELECT d.id FROM data_detail d LEFT JOIN processed_article a ON a.detail_id=d.id
            WHERE {ArticleInputs.NotDue} IS TRUE ORDER BY d.id
            """, CancellationToken.None, ArticleInputs.Parameters());
        CollectionAssert.AreEqual(new long[] { 7, 8, 21, 23 }, excluded);

        var full = await ArticleQueue.TakeAsync(worker, options, false, default);
        long[] all = [1, 2, 3, 4, 5, 6, 12, 13, 14, 15, 16, 17, 18, 19, 20, 22, 24];
        CollectionAssert.AreEqual(all, full.Rows.Select(row => row.Id).ToArray());

        var fair = await ArticleQueue.TakeAsync(worker, options, true, default);
        Assert.IsFalse(fair.QueueEmpty);
        // 首次或原文变化、到期重试、换版各取一条。换版及原文变化不继承旧版内容失败次数。
        long[] order = [1, 16, 3, 2, 6, 4, 12, 5, 13, 17, 20, 24];
        CollectionAssert.AreEqual(order, fair.Rows.Select(row => row.Id).ToArray());
        Assert.AreEqual(1, fair.NextLane);
        var available = full.Rows.Where(row => row.Id is not (14 or 15 or 18 or 19 or 22)).ToArray();
        CollectionAssert.AreEquivalent(available, fair.Rows);
        foreach (var row in fair.Rows)
        {
            var code = row.Id switch { 2 or 4 or 16 => "ths.flash", 24 => "eastmoney.news", _ => "ths.today" };
            Assert.AreEqual(code, row.Code, $"详情 {row.Id}");
            Assert.AreEqual(row.Id is 6 or 16 ? 2 : 0, row.Failures, $"详情 {row.Id}");
        }
        await ArticleQueue.SaveHeartbeatAsync(worker, options, fair, 0, 0, 0, default);
        await transaction.CommitAsync();
        await AssertMatrixHeartbeatAsync(db);
    });

    /// <summary>全部受锁和真正空队列都领不到输入，只有后者可以跳过心跳复核。</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(true)]
    [DataRow(false)]
    public Task QueueMatrixSeparatesLockedFromEmpty(bool locked) => WithMatrixAsync(async (db, worker) =>
    {
        var options = new BatchOptions(30, null, null);
        await using var blocker = await db.BeginTransactionAsync();
        if (locked)
        {
            await QueryAsync(db, "SELECT id FROM data_detail FOR UPDATE");
        }
        else
        {
            await QueryAsync(db, "UPDATE data_detail SET exec_status='failed'");
            await blocker.CommitAsync();
        }
        await using var transaction = await worker.BeginTransactionAsync();
        await worker.ExecuteAsync("SET LOCAL lock_timeout='1s'", CancellationToken.None);
        var batch = await ArticleQueue.TakeAsync(worker, options, true, default);
        Assert.IsEmpty(batch.Rows);
        Assert.AreEqual(!locked, batch.QueueEmpty);
        await ArticleQueue.SaveHeartbeatAsync(worker, options, batch, 0, 0, 0, default);
        await transaction.CommitAsync();
        if (locked)
        {
            await blocker.RollbackAsync();
            await AssertMatrixHeartbeatAsync(db);
        }
        else
        {
            Assert.AreEqual(true, await QueryAsync(db, """
                SELECT pending_count=0 AND fresh_pending=0 AND upgrade_pending=0 AND retry_pending=0
                    AND oldest_ready_at IS NULL AND upgrade_since IS NULL AND last_success_at IS NULL
                FROM sys_article_job WHERE kind='incremental'
                """));
        }
    });

    /// <summary>区间重放不能跳过中间锁，即便该行已经是当前版本。解除后还要读到无适配器和采集非成功行。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task QueueMatrixReplayWaitsForEveryId() => WithMatrixAsync(async (db, worker) =>
    {
        var range = new BatchOptions(10, 7, 12);
        await using var blocker = await db.BeginTransactionAsync();
        await QueryAsync(db, "SELECT id FROM data_detail WHERE id=8 FOR UPDATE");
        await using (var blocked = await worker.BeginTransactionAsync())
        {
            await worker.ExecuteAsync("SET LOCAL lock_timeout='200ms'", CancellationToken.None);
            var failure = await Assert.ThrowsExactlyAsync<PostgresException>(() => ArticleQueue.TakeAsync(worker, range, false, default));
            Assert.AreEqual(PostgresErrorCodes.LockNotAvailable, failure.SqlState);
            await blocked.RollbackAsync();
        }
        await blocker.RollbackAsync();
        await using var resumed = await worker.BeginTransactionAsync();
        var batch = await ArticleQueue.TakeAsync(worker, range, false, default);
        CollectionAssert.AreEqual(new long[] { 7, 8, 9, 10, 11, 12 }, batch.Rows.Select(row => row.Id).ToArray());
        CollectionAssert.AreEqual(new long[] { 9, 10, 11 }, batch.Rows.Where(row => row.Code is null).Select(row => row.Id).ToArray());
        await resumed.CommitAsync();
    });

    /// <summary>在未执行正文加工前保存心跳。首批最老的可执行时间来自新增输入，换版积压从首次发现起算。</summary>
    private static async Task AssertMatrixHeartbeatAsync(NpgsqlConnection db)
    {
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT pending_count=12 AND fresh_pending=7 AND retry_pending=2 AND upgrade_pending=3
                AND oldest_ready_at=(SELECT update_time FROM data_detail WHERE id=1)
                AND upgrade_since=update_time AND last_success_at IS NULL
            FROM sys_article_job WHERE kind='incremental'
            """));
    }
}
