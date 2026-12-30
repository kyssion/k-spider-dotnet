using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

[TestClass]
public sealed partial class ArticleTests
{
    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + "_detail.html"));

    /// <summary>解析器版本属于已保存的结果。同站正文和快讯各自独立升级。</summary>
    [TestMethod]
    [DataRow("stats.zxfb", "www.stats.gov.cn", 2)]
    [DataRow("sina.finance", "finance.sina.com.cn", 3)]
    [DataRow("nbd.news", "www.nbd.com.cn", 2)]
    [DataRow("csrc.news", "www.csrc.gov.cn", 2)]
    [DataRow("ths.today", "news.10jqka.com.cn", 2)]
    [DataRow("ths.flash", "news.10jqka.com.cn", 1)]
    [DataRow("glh.live", "www.gelonghui.com", 1)]
    [DataRow("wscn.article", "api-one-wscn.awtmt.com", 1)]
    [DataRow("eastmoney.news", "newsinfo.eastmoney.com", 1)]
    public void ParserRetainsInputIdentity(string code, string host, int version)
    {
        var parser = ArticleParser.All.Single(p => p.Code == code);
        Assert.AreEqual(host, parser.Host);
        Assert.AreEqual(version, parser.Version);
    }

    [TestMethod]
    [DataRow("stats.zxfb", "stats_policy", "中国采购经理指数", "制造业")]
    [DataRow("sina.finance", "sina_article", "美光", "美元")]
    [DataRow("nbd.news", "nbd_article", "电池回收", "回收")]
    [DataRow("csrc.news", "csrc_policy", "吴清主席会见", "穆巴拉克")]
    [DataRow("ths.today", "ths_article", "四箭齐发", "抵押补充贷款")]
    public void ParsesRegisteredResponseAndRejectsMissingBody(string code, string file, string title, string body)
    {
        var parser = ArticleParser.All.Single(p => p.Code == code);
        var result = parser.Parse(Fixture(file));
        Assert.IsNotNull(result);
        Assert.Contains(title, result.Value.Title);
        Assert.Contains(body, result.Value.Body);
        Assert.DoesNotContain("<script", result.Value.Body);
        Assert.DoesNotContain("1.jpg", result.Value.Body);
        Assert.DoesNotContain("政府网站年度报表", result.Value.Title);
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

    /// <summary>周期模式限制频率且绝不反复执行命令行指定的范围。</summary>
    [TestMethod]
    public void WatchIsBoundedAndMutuallyExclusiveWithReplay()
    {
        Assert.IsTrue(BatchOptions.TryParse(["--watch", "10", "--limit", "2"], out var batch));
        Assert.AreEqual(new BatchOptions(2, null, null, 10), batch);
        Assert.IsFalse(BatchOptions.TryParse(["--watch", "0"], out _));
        Assert.IsFalse(BatchOptions.TryParse(["--watch", "86401"], out _));
        Assert.IsFalse(BatchOptions.TryParse(["--watch", "2", "--replay", "1", "2"], out _));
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
            await Sql("UPDATE processed_article SET parser_version=1 WHERE detail_id=1");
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
            // 同一作业跨两个进程实例恢复。增量轮次不能将已成功的文章再次计入待办。
            await Sql(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "002_sys_tables.sql")));
            await Sql("INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',2,3)");
            await store.RunCycleAsync(1, default);
            Assert.AreEqual(2L, await Sql("SELECT last_id FROM sys_article_job WHERE status='queued'"));
            await new ArticleRepository(options.ConnectionString).RunCycleAsync(1, default);
            Assert.AreEqual(2L, await Sql("SELECT succeeded FROM sys_article_job WHERE kind='replay' AND status='completed'"));
            Assert.AreEqual(0L, await Sql("SELECT max(pending_count) FROM sys_article_job WHERE kind='incremental'"));
            Assert.AreEqual(1L, await Sql("SELECT count(*) FROM processed_article WHERE title='old'"));
            await Sql("UPDATE processed_article SET title='old' WHERE detail_id=3");
            await Sql("ALTER TABLE processed_article ADD CHECK (detail_id<>3 OR title='old')");
            await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunAsync(new BatchOptions(10, 1, 3), default));
            await Sql("INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,3)");
            await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(10, default));
            Assert.AreEqual(0L, await Sql("SELECT last_id FROM sys_article_job WHERE status='queued'"));
            Assert.AreEqual("old", await Sql("SELECT title FROM processed_article WHERE detail_id=1"));
            Assert.AreEqual(3L, await Sql("SELECT count(*) FROM data_detail WHERE exec_status='success'"));
            var broken = (long)(await Sql("SELECT id FROM sys_article_job WHERE status='queued'"))!;
            Assert.AreEqual(true, await Sql($"SELECT next_attempt_at>now() AND storage_failures=1 AND last_error='重放存储失败（23514）' FROM sys_article_job WHERE id={broken}"));
            await Sql("INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',2,2)");
            await new ArticleRepository(options.ConnectionString).RunCycleAsync(10, default);
            Assert.AreEqual(1L, await Sql("SELECT succeeded FROM sys_article_job WHERE from_id=2 AND to_id=2 AND status='completed'"));
            // 拒写详情同时属于增量候选时，不能回滚同批的健康文章。新的原文版本不继承隔离。
            await Sql("UPDATE data_detail SET update_time=clock_timestamp() WHERE id=3");
            // 推进数据库里的重试时刻，无需依赖墙钟等待。新到文章由独立的增量事务提交。
            await Sql($"UPDATE sys_article_job SET next_attempt_at=now() WHERE id={broken}");
            await AddAsync(db, raw);
            await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(10, default));
            Assert.AreEqual(0L, await Sql("SELECT last_id FROM sys_article_job WHERE status='queued'"));
            Assert.AreEqual("success", await Sql("SELECT status FROM processed_article WHERE detail_id=4"));
            for (var i = 3; i <= 5; i++)
            {
                await Sql($"UPDATE sys_article_job SET next_attempt_at=now() WHERE id={broken}");
                await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(10, default));
                Assert.AreEqual(i, await Sql($"SELECT storage_failures FROM sys_article_job WHERE id={broken}"));
            }
            Assert.AreEqual(3L, await Sql($"SELECT storage_detail_id FROM sys_article_job WHERE id={broken}"));
            Assert.AreEqual(true, await Sql($"SELECT status='paused' AND last_id=0 AND next_attempt_at IS NULL FROM sys_article_job WHERE id={broken}"));
            Assert.AreEqual(0, await Sql("SELECT fail_count FROM processed_article WHERE detail_id=3"));
            await Sql("""
                UPDATE data_detail SET adapter='unknown' WHERE id=4;
                INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',4,4),('replay','queued',5,6)
                """);
            // 两个进程各取一条。跳过的详情推进游标，空范围保持零。
            await Task.WhenAll(store.RunCycleAsync(1, default),
                new ArticleRepository(options.ConnectionString).RunCycleAsync(1, default));
            Assert.AreEqual(true, await Sql("SELECT skipped=1 AND last_id=4 AND succeeded=0 AND failed=0 FROM sys_article_job WHERE from_id=4 AND status='completed'"));
            Assert.AreEqual(true, await Sql("SELECT skipped=0 AND last_id=0 FROM sys_article_job WHERE from_id=5 AND status='completed'"));
            Assert.AreEqual(1L, await Sql("SELECT count(*) FROM sys_article_job WHERE status='paused'"));
            await Sql("UPDATE data_detail SET update_time=clock_timestamp() WHERE id=3");
            await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(1, default));
            Assert.AreEqual(1, await Sql("SELECT attempts FROM sys_article_fault WHERE detail_id=3"));
            // 清空重放影响，批首和批中同时拒写，健康行仍须提交。
            await Sql("""
                DELETE FROM sys_article_job;
                ALTER TABLE processed_article ADD CONSTRAINT reject_six CHECK (detail_id<>6);
                UPDATE sys_article_fault SET next_attempt_at=now();
                """);
            await AddAsync(db, raw);
            await AddAsync(db, raw);
            await AddAsync(db, raw);
            var rejection = await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(10, default));
            Assert.AreEqual(2, rejection.IsolatedCount);
            Assert.AreEqual(2L, await Sql("SELECT count(*) FROM sys_article_fault WHERE next_attempt_at>now()"));
            Assert.AreEqual(2L, await Sql("SELECT count(*) FROM processed_article WHERE detail_id IN (5,7) AND status='success'"));
            Assert.AreEqual(true, await Sql("SELECT succeeded=2 AND failed=0 AND pending_count=0 FROM sys_article_job"));
            await new ArticleRepository(options.ConnectionString).RunCycleAsync(10, default);
            Assert.AreEqual(1, await Sql("SELECT attempts FROM sys_article_fault WHERE detail_id=6"));
            for (var n = 2; n <= 5; n++)
            {
                await Sql("UPDATE sys_article_fault SET next_attempt_at=now() WHERE detail_id=6");
                await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(10, default));
            }
            Assert.AreEqual(true, await Sql("SELECT attempts=5 AND next_attempt_at IS NULL FROM sys_article_fault WHERE detail_id=6"));
            var old = await Sql("SELECT id FROM sys_article_fault WHERE detail_id=6");
            await Sql("UPDATE data_detail SET update_time=clock_timestamp() WHERE id=6");
            await Assert.ThrowsExactlyAsync<KDbException>(() => store.RunCycleAsync(10, default));
            Assert.AreNotEqual(old, await Sql("SELECT id FROM sys_article_fault WHERE detail_id=6"));
            Assert.AreEqual(1, await Sql("SELECT attempts FROM sys_article_fault WHERE detail_id=6"));
            await Sql("""
                ALTER TABLE processed_article DROP CONSTRAINT reject_six;
                UPDATE sys_article_fault SET next_attempt_at=now() WHERE detail_id=6;
                """);
            await store.RunCycleAsync(10, default);
            Assert.AreEqual(0L, await Sql("SELECT count(*) FROM sys_article_fault WHERE detail_id=6"));
            Assert.AreEqual("success", await Sql("SELECT status FROM processed_article WHERE detail_id=6"));
        }
        finally
        {
            await Sql($"DROP SCHEMA {schema} CASCADE");
        }
    }
}
