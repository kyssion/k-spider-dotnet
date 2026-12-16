using KSpider.Crawler.Adapter;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

/// <summary>只写入本次随机生成的编码并清理，需提供已初始化业务表的专用联调库。</summary>
[TestClass]
[TestCategory("Live")]
public sealed class AdapterCatalogLiveTests
{
    [TestMethod]
    public async Task RepeatedAndConcurrentReportsPreserveHistoryAndRejectRoleConflicts()
    {
        var connection = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_DB");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Assert.Inconclusive("未提供 K_SPIDER_LIVE_DB");
        }

        var prefix = $"test-{Guid.NewGuid():N}";
        var feed = new AdapterMetadata(prefix + ".a", "source", "旧名称", "parser", null);
        var article = new AdapterMetadata(prefix + ".b", "detail", "正文", "detail.parser", "参数");
        var catalog = new PostgresAdapterCatalog(connection);
        var ct = CancellationToken.None;
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        try
        {
            var counts = await Task.WhenAll(
                catalog.SynchronizeAsync([feed, article], ct),
                catalog.SynchronizeAsync([feed, article], ct));
            Assert.AreEqual(2, counts.Sum());
            var initial = await ReadAsync(db, feed.Code);
            Assert.AreEqual(0, await catalog.SynchronizeAsync([feed], ct));
            Assert.AreEqual(initial, await ReadAsync(db, feed.Code));
            Assert.AreEqual(article.Name, (await ReadAsync(db, article.Code)).Name);

            var update = feed with { Name = "新名称", Description = "说明", ParserCode = "v2" };
            await Assert.ThrowsExactlyAsync<AdapterRoleConflictException>(() =>
                catalog.SynchronizeAsync([update, article with { Type = "source" }], ct));
            Assert.AreEqual(initial, await ReadAsync(db, feed.Code));
            Assert.AreEqual(1, await catalog.SynchronizeAsync([update], ct));
            var latest = await ReadAsync(db, feed.Code);
            Assert.AreEqual(update.Name, latest.Name);
            Assert.AreEqual(update.Description, latest.Description);
            Assert.AreEqual(update.ParserCode, latest.ParserCode);
            Assert.IsTrue(latest.Updated > initial.Updated);
        }
        finally
        {
            await using var clean = new NpgsqlCommand("DELETE FROM crawler_adapter WHERE code IN (@a, @b)", db);
            clean.Parameters.AddWithValue("a", feed.Code);
            clean.Parameters.AddWithValue("b", article.Code);
            await clean.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task<(string Name, string ParserCode, string? Description, DateTime Updated)> ReadAsync(
        NpgsqlConnection connection, string code)
    {
        await using var query = new NpgsqlCommand(
            "SELECT name, parser_code, description, update_time FROM crawler_adapter WHERE code=@code", connection);
        query.Parameters.AddWithValue("code", code);
        await using var reader = await query.ExecuteReaderAsync();
        Assert.IsTrue(await reader.ReadAsync());
        return (reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetDateTime(3));
    }
}
