using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

[TestClass]
public sealed class ArticleTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + "_detail.html"));

    [TestMethod]
    [DataRow("stats.zxfb", "stats_policy", "中国采购经理指数", "制造业")]
    [DataRow("sina.finance", "sina_article", "美光", "美元")]
    [DataRow("nbd.news", "nbd_article", "电池回收", "回收")]
    public void ParsesRegisteredResponseAndRejectsMissingBody(string code, string file, string title, string body)
    {
        var parser = ArticleParser.All.Single(p => p.Code == code);
        var result = parser.Parse(Fixture(file));
        Assert.IsNotNull(result);
        Assert.Contains(title, result.Value.Title);
        Assert.Contains(body, result.Value.Body);
        Assert.DoesNotContain("<script", result.Value.Body);
        Assert.IsNull(parser.Parse([]));
        Assert.IsNull(parser.Parse([0xff]));
    }

    [TestMethod]
    public void RequiresExplicitValidReplayRange()
    {
        Assert.IsTrue(BatchOptions.TryParse(["--limit", "2", "--replay", "1", "5"], out var batch));
        Assert.AreEqual(new BatchOptions(2, 1, 5), batch);
        Assert.IsFalse(BatchOptions.TryParse(["--replay", "5", "1"], out _));
        Assert.IsFalse(BatchOptions.TryParse(["--limit", "--replay", "1", "5"], out _));
        Assert.IsFalse(BatchOptions.TryParse(["--replay", "1"], out _));
        Assert.IsFalse(BatchOptions.TryParse(["--limit", "1001"], out _));
    }

    /// <summary>用两条独立连接重现旧事务晚提交。每次新建 schema，断言覆盖、退避与事务回滚。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public async Task LateCommitRetryReplayAndRollback()
    {
        var connection = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_DB");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Assert.Inconclusive("请设置独立测试库");
        }
        var schema = $"article_{Guid.NewGuid():N}";
        var options = new NpgsqlConnectionStringBuilder(connection) { SearchPath = schema, Pooling = false };
        await using var db = new NpgsqlConnection(options.ConnectionString);
        await db.OpenAsync();
        async Task<object?> Sql(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, db);
            return await cmd.ExecuteScalarAsync();
        }
        async Task AddAsync(NpgsqlConnection session, byte[] bytes)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
                VALUES (1,1,gen_random_uuid()::text,'https://www.stats.gov.cn/sj/zxfb/','stats.zxfb.detail',@raw)
                """, session);
            cmd.Parameters.AddWithValue("raw", bytes);
            await cmd.ExecuteNonQueryAsync();
        }
        await Sql($"CREATE SCHEMA {schema}");
        try
        {
            await Sql(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "001_business_tables.sql")));
            await Sql("""
                INSERT INTO channel_category(name,path) VALUES ('演练','run');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'新闻','s','d');
                INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw) VALUES (1,'k','s','d','');
                """);
            var store = new ArticleRepository(options.ConnectionString);
            var batch = new BatchOptions(10, null, null);
            await using var late = new NpgsqlConnection(options.ConnectionString);
            await late.OpenAsync();
            await using var transaction = await late.BeginTransactionAsync();
            var raw = Fixture("stats_policy");
            await AddAsync(late, raw);
            await AddAsync(db, raw);
            Assert.AreEqual((1, 0, 2L), await store.RunAsync(batch, default));
            await transaction.CommitAsync();
            Assert.AreEqual((1, 0, 1L), await store.RunAsync(batch, default));
            Assert.AreEqual((0, 0, 0L), await store.RunAsync(batch, default));
            await Sql("UPDATE processed_article SET parser_version=2 WHERE detail_id=1");
            Assert.AreEqual((1, 0, 1L), await store.RunAsync(batch, default));
            await AddAsync(db, []);
            Assert.AreEqual((0, 1, 3L), await store.RunAsync(batch, default));
            Assert.AreEqual((0, 0, 0L), await store.RunAsync(batch, default));
            await Sql("UPDATE processed_article SET next_retry_at=now() WHERE detail_id=3");
            Assert.AreEqual((0, 1, 3L), await store.RunAsync(batch, default));
            Assert.AreEqual(2, await Sql("SELECT fail_count FROM processed_article WHERE detail_id=3"));
            await Sql("UPDATE data_detail SET raw=(SELECT raw FROM data_detail WHERE id=1),update_time=now() WHERE id=3");
            Assert.AreEqual((1, 0, 3L), await store.RunAsync(batch, default));
            Assert.AreEqual(0, await Sql("SELECT fail_count FROM processed_article WHERE detail_id=3"));
            await Sql("UPDATE processed_article SET title='old'");
            Assert.AreEqual((1, 0, 2L), await store.RunAsync(new BatchOptions(10, 2, 2), default));
            Assert.AreEqual(2L, await Sql("SELECT count(*) FROM processed_article WHERE title='old'"));
            // 重放范围超过单批上限时必须继续翻页，区间外的第一条保持不变。
            Assert.AreEqual((2, 0, 3L), await store.RunAsync(new BatchOptions(1, 2, 3), default));
            Assert.AreEqual(1L, await Sql("SELECT count(*) FROM processed_article WHERE title='old'"));
            await Sql("UPDATE processed_article SET title='old' WHERE detail_id=3");
            await Sql("ALTER TABLE processed_article ADD CHECK (detail_id<>3 OR title='old')");
            await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunAsync(new BatchOptions(10, 1, 3), default));
            Assert.AreEqual("old", await Sql("SELECT title FROM processed_article WHERE detail_id=1"));
            Assert.AreEqual(3L, await Sql("SELECT count(*) FROM data_detail WHERE exec_status='success'"));
        }
        finally
        {
            await Sql($"DROP SCHEMA {schema} CASCADE");
        }
    }
}
