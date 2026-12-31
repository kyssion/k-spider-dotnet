using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>只在本次独立 schema 中建立队列。错误样本用登记的异站稿件模拟正文不匹配。</summary>
    private static Task WithQueueAsync(Func<NpgsqlConnection, string, Task> verify) =>
        WithQueueDatabaseAsync(async (db, connection) =>
        {
            await using var seed = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('回归','test');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'新闻','s','d');
                INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw) VALUES (1,'k','s','d','');
                INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,update_time)
                SELECT 1,1,n::text,'https://www.stats.gov.cn/sj/zxfb/','stats.zxfb.detail',
                    CASE WHEN n<=4 THEN @bad ELSE @good END,now()+n*interval '1 microsecond' FROM generate_series(1,8) n;
                """, db);
            seed.Parameters.AddWithValue("bad", Fixture("sina_article"));
            seed.Parameters.AddWithValue("good", Fixture("stats_policy"));
            await seed.ExecuteNonQueryAsync();
            await verify(db, connection);
        });

    /// <summary>只加载基线，允许差分测试独立构造输入，保持其他用例的八篇夹具和连接寿命。</summary>
    private static async Task WithQueueDatabaseAsync(Func<NpgsqlConnection, string, Task> verify)
    {
        var source = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_DB");
        if (string.IsNullOrWhiteSpace(source))
        {
            Assert.Inconclusive("请设置独立测试库");
        }
        var schema = $"queue_{Guid.NewGuid():N}";
        var options = new NpgsqlConnectionStringBuilder(source) { SearchPath = schema, Pooling = false, ApplicationName = schema };
        await using var db = new NpgsqlConnection(options.ConnectionString);
        await db.OpenAsync();
        await QueryAsync(db, $"CREATE SCHEMA {schema}");
        try
        {
            foreach (var file in new[] { "001_business_tables.sql", "002_sys_tables.sql" })
            {
                await QueryAsync(db, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", file)));
            }
            await verify(db, options.ConnectionString);
        }
        finally
        {
            await QueryAsync(db, $"DROP SCHEMA {schema} CASCADE");
        }
    }

    private static async Task<object?> QueryAsync(NpgsqlConnection db, string sql)
    {
        await using var command = new NpgsqlCommand(sql, db);
        return await command.ExecuteScalarAsync();
    }

    /// <summary>刻意保留地址与更新时间，让预筛只能靠详情编码识别同花顺的输入切换。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task SharedHostSwitchesParserWithoutChangingAddressOrTime() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        var page = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ths_flash_page1.json"));
        var item = JsonElement.Parse(page).GetProperty("data").GetProperty("list")[0];
        await QueryAsync(db, """
            DELETE FROM data_detail WHERE id>2;
            UPDATE data_detail SET fetch_url='https://news.10jqka.com.cn/20260930/c680400243.shtml',
                adapter='glh.live.detail'
            """);
        async Task CheckAsync(string adapter, byte[] raw, string expected)
        {
            await using var update = new NpgsqlCommand("UPDATE data_detail SET adapter=@adapter,raw=@raw WHERE id=1", db);
            update.Parameters.AddWithValue("adapter", adapter);
            update.Parameters.AddWithValue("raw", raw);
            await update.ExecuteNonQueryAsync();
            await store.RunCycleAsync(2, default);
            // 另一行仅主机相符，不能借用本站任一解析器。
            Assert.AreEqual(1L, await QueryAsync(db, "SELECT count(*) FROM processed_article"));
            Assert.AreEqual(expected, await QueryAsync(db, """
                SELECT parser_code||'/'||parser_version FROM processed_article WHERE detail_id=1 AND status='success'
                """));
        }
        await CheckAsync("web.html.detail", Fixture("ths_article"), "ths.today/2");
        await CheckAsync("ths.flash.detail", Encoding.UTF8.GetBytes(item.GetRawText()), "ths.flash/1");
        await CheckAsync("web.html.detail", Fixture("ths_article"), "ths.today/2");
    });

    /// <summary>无重试时填满新输入，混合积压时跳过外部锁并互借，单条批量跨进程轮转。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task FairCycleSharesAndBorrowsSlots() => WithQueueAsync(async (db, connection) =>
    {
        Task Cycle(int limit) => new ArticleRepository(connection).RunCycleAsync(limit, default);
        await Cycle(4);
        Assert.AreEqual(4L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE status='failed'"));
        const string due = "UPDATE processed_article SET next_retry_at=now()-interval '1 second' WHERE status='failed'";
        await QueryAsync(db, due);
        await Cycle(1);
        Assert.AreEqual(2, await QueryAsync(db, "SELECT fail_count FROM processed_article WHERE detail_id=1"));
        await Cycle(1);
        Assert.AreEqual("success", await QueryAsync(db, "SELECT status FROM processed_article WHERE detail_id=5"));
        await QueryAsync(db, due);
        await using (var block = await db.BeginTransactionAsync())
        {
            await QueryAsync(db, "SELECT id FROM data_detail WHERE id=6 FOR UPDATE");
            await Cycle(4);
            await block.CommitAsync();
        }
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE detail_id=6"));
        Assert.AreEqual(3L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE status='success'"));
        Assert.AreEqual(7L, await QueryAsync(db, "SELECT sum(fail_count) FROM processed_article"));
        await QueryAsync(db, due);
        await Cycle(4);
        Assert.AreEqual("success", await QueryAsync(db, "SELECT status FROM processed_article WHERE detail_id=6"));
        Assert.AreEqual(10L, await QueryAsync(db, "SELECT sum(fail_count) FROM processed_article"));
        Assert.AreEqual(1L, await QueryAsync(db, "SELECT pending_count FROM sys_article_job ORDER BY id DESC LIMIT 1"));
    });

    /// <summary>两类候选都超过各自份额时，较早的失败不能占满批次，重试也不能被新稿挤出。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task BothQueuesAdvanceUnderPressure() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        await store.RunCycleAsync(4, default);
        for (var cycle = 1; cycle <= 4; cycle++)
        {
            await QueryAsync(db, "UPDATE processed_article SET next_retry_at=now()-interval '1 second' WHERE status='failed' AND fail_count=1");
            await store.RunCycleAsync(2, default);
            Assert.AreEqual((long)cycle, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE status='success'"));
            Assert.AreEqual((long)cycle, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE fail_count=2"));
        }
    });

    /// <summary>强制两个事务都在详情锁上等待，确保测试包含锁前旧快照。覆盖独立命令和排队作业。</summary>
    [TestMethod]
    [TestCategory("Live")]
    [DataRow(false)]
    [DataRow(true)]
    public Task ConcurrentReplayCountsEveryFailure(bool queued) => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(connection);
        var replay = new BatchOptions(1, 1, 1);
        if (queued)
        {
            await QueryAsync(db, """
                INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,1),('replay','queued',1,1)
                """);
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task Run() => queued ? store.RunCycleAsync(1, timeout.Token) : store.RunAsync(replay, timeout.Token);
        await using var block = await db.BeginTransactionAsync(timeout.Token);
        await QueryAsync(db, "SELECT id FROM data_detail WHERE id=1 FOR UPDATE");
        var both = Task.WhenAll(Run(), Run());
        try
        {
            while (true)
            {
                await QueryAsync(db, "SELECT pg_stat_clear_snapshot()");
                if (await QueryAsync(db, """
                    SELECT count(*) FROM pg_stat_activity WHERE application_name=current_schema() AND wait_event_type='Lock'
                    """) is 2L)
                {
                    break;
                }
                await Task.Delay(25, timeout.Token);
            }
        }
        finally
        {
            await block.CommitAsync();
            await both;
        }
        Assert.AreEqual(2, await QueryAsync(db, "SELECT fail_count FROM processed_article WHERE detail_id=1"));
        Assert.AreEqual(true, await QueryAsync(db, """
            SELECT next_retry_at-update_time=interval '2 minutes' FROM processed_article WHERE detail_id=1
            """));
        if (queued)
        {
            Assert.AreEqual(2L, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE kind='replay' AND failed=1 AND status='completed'"));
        }
        await QueryAsync(db, "UPDATE data_detail SET update_time=clock_timestamp() WHERE id=1");
        await store.RunAsync(replay, timeout.Token);
        Assert.AreEqual(1, await QueryAsync(db, "SELECT fail_count FROM processed_article WHERE detail_id=1"));
    });
}
