using KSpider.Admin.Reconciliation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>监控展示尚无当前结果的全部详情，含暂不可执行的隔离和重放阻塞项。失败统计也包含未到期的当前失败。</summary>
    [TestMethod]
    public Task QueueMatrixSeparatesCoverageFromRunnableWork() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ArticleQueueMatrix.sql");
        await using var seed = new NpgsqlCommand(await File.ReadAllTextAsync(path, ct), db);
        await seed.ExecuteNonQueryAsync(ct);
        var query = services.GetRequiredService<OperationsQuery>();
        foreach (var preview in PreviewModes)
        {
            var summary = await query.ReadAsync(ct, preview: preview);
            Assert.AreEqual((14L, 4L, 2L, 4L), (summary.WaitingArticles, summary.FailedArticles,
                summary.UnsupportedDetails, summary.IncrementalFaults));
            Assert.IsNull(summary.Incremental);
            Assert.IsNull(summary.Pending);
        }
        var quality = (await query.ArticleQualityAsync(ct)).Single();
        Assert.AreEqual((23L, 3L, 4L, 14L, 2L), (quality.Details, quality.Readable, quality.Failed, quality.Waiting, quality.Unsupported));

        // 逐篇隔离检查，避免两种格式反填后恰好抵消总数。11 原本采集失败，始终不可进入统计。
        await using var isolate = new NpgsqlCommand("""
            UPDATE data_detail SET exec_status=CASE WHEN id=@id AND id<>11 THEN 'success' ELSE 'failed' END
            WHERE exec_status='success' OR id=@id
            """, db);
        var id = isolate.Parameters.Add("id", NpgsqlTypes.NpgsqlDbType.Bigint);
        for (var number = 1; number <= 24; number++)
        {
            id.Value = (long)number;
            await isolate.ExecuteNonQueryAsync(ct);
            var view = await query.ReadAsync(ct, preview: false);
            var expected = number switch
            {
                6 or 7 or 16 or 22 => (0L, 1L, 0L),
                9 or 10 => (0L, 0L, 1L),
                8 or 11 or 21 or 23 => (0L, 0L, 0L),
                _ => (1L, 0L, 0L),
            };
            Assert.AreEqual(expected, (view.WaitingArticles, view.FailedArticles, view.UnsupportedDetails), $"详情 {number}");
            Assert.AreEqual(number is 14 or 15 or 16 or 22 ? 1L : 0L, view.IncrementalFaults, $"详情 {number}");
        }
    });
}
