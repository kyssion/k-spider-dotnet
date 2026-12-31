using System.Net.Http.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>正文检索只经 HTTP 入口核对分页、匹配与取消。等待检查限定到本例的 schema。</summary>
public sealed partial class ConsoleLiveTests
{
    /// <summary>只有观察到数据库实际等待后才断开客户端，持锁期间确认驱动已取消查询，同词可重新执行。</summary>
    [TestMethod]
    public Task AbandonedSearchReleasesDatabaseWait() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        var path = "/api/articles?q=" + Uri.EscapeDataString("市场");
        using var reader = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using var block = await db.BeginTransactionAsync(ct);
        await using var sql = new NpgsqlCommand("LOCK TABLE processed_article IN ACCESS EXCLUSIVE MODE", db);
        await sql.ExecuteNonQueryAsync(ct);
        // 只观察本例独立 schema 中的关系锁。上限短于驱动的语句超时，防止靠自然超时通过。
        sql.CommandText = """
            SELECT EXISTS(SELECT FROM pg_locks WHERE relation='processed_article'::regclass
                AND database=(SELECT oid FROM pg_database WHERE datname=current_database())
                AND mode='AccessShareLock' AND NOT granted)
            """;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        async Task WaitForReaderAsync(bool waiting)
        {
            while ((bool)(await sql.ExecuteScalarAsync(deadline.Token))! != waiting)
            {
                await Task.Delay(15, deadline.Token);
            }
        }
        var pending = client.GetFromJsonAsync<PageResponse<ArticleView>>(path, reader.Token);
        await WaitForReaderAsync(true);
        await reader.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        await WaitForReaderAsync(false);
        await block.RollbackAsync(ct);
        var next = await client.GetFromJsonAsync<PageResponse<ArticleView>>(path, ct);
        Assert.AreEqual(0L, next!.Total);
        Assert.IsEmpty(next.Items);
    });

    /// <summary>正文末尾、标题和两个字段同时命中时按文章去重。并发翻页、筛选和后续更新不得沿用旧总数。</summary>
    [TestMethod]
    public Task ConcurrentArticlePagesPreserveLiteralMatchesAndFreshTotals() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('回归','search');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
            VALUES (1,'第一路','s','d'),(1,'第二路','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw)
            SELECT id,id::text,'s','d','' FROM channel ORDER BY channel.id;
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            SELECT CASE WHEN n=3 THEN 2 ELSE 1 END,CASE WHEN n=3 THEN 2 ELSE 1 END,n::text,
                'https://www.stats.gov.cn/'||n,'stats.zxfb.detail','' FROM generate_series(1,4) n ORDER BY n;
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,update_time)
            SELECT id,update_time,'stats.zxfb',2,fetch_url,
                CASE WHEN id IN (1,3) THEN '命中A!%_B' ELSE '标题' END,
                repeat('长文',3000)||CASE WHEN id IN (2,3) THEN '命中a!%_b' ELSE '命中a!xxb' END,'success',now()
            FROM data_detail ORDER BY id;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var path = "/api/articles?q=" + Uri.EscapeDataString("命中A!%_b") + "&pageSize=1";
        async Task<PageResponse<ArticleView>> PageAsync(string extra) =>
            (await client.GetFromJsonAsync<PageResponse<ArticleView>>(path + extra, ct))!;
        var pages = await Task.WhenAll(PageAsync(""), PageAsync("&page=2"), PageAsync("&page=4"),
            PageAsync("&channelId=1&status=success"), PageAsync("&status=failed"), PageAsync(""));
        CollectionAssert.AreEqual(new long[] { 3, 3, 3, 2, 0, 3 }, pages.Select(p => p.Total).ToArray());
        CollectionAssert.AreEqual(new long[] { 3, 2, 2, 3 }, pages.SelectMany(p => p.Items).Select(a => a.Id).ToArray());
        Assert.IsTrue(pages.SelectMany(p => p.Items).All(a => a.Body is null));
        // 直接匹配短汉字与原折叠路径都要覆盖重复命中、越界总数和有大小写的相邻字符。
        foreach (var (word, count) in new[] { ("中", 4), ("命中", 4), ("标题", 2), ("命中a", 4), ("空缺", 0) })
        {
            var url = "/api/articles?pageSize=2&q=" + Uri.EscapeDataString(word);
            var first = await client.GetFromJsonAsync<PageResponse<ArticleView>>(url, ct);
            var beyond = await client.GetFromJsonAsync<PageResponse<ArticleView>>(url + "&page=3", ct);
            Assert.AreEqual((long)count, first!.Total, word);
            Assert.AreEqual(first.Total, beyond!.Total, word);
            Assert.IsEmpty(beyond.Items);
            CollectionAssert.AreEqual(count == 0 ? Array.Empty<long>() : new long[] { 4, word == "标题" ? 2 : 3 },
                first.Items.Select(a => a.Id).ToArray(), word);
        }
        seed.CommandText = "UPDATE processed_article SET body='命中A!%_B' WHERE id=4";
        Assert.AreEqual(1, await seed.ExecuteNonQueryAsync(ct));
        var updated = await PageAsync("");
        Assert.AreEqual(4L, updated.Total);
        Assert.AreEqual(4L, updated.Items.Single().Id);
    });

    /// <summary>汉字恰好占满字段时仍命中。另一字段过短不能阻止匹配，也不能跨标题与正文拼接。</summary>
    [TestMethod]
    public Task ShortSearchChecksTitleAndBodySeparately() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('短词','short');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'短词','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw) VALUES (1,'k','s','d','');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            SELECT 1,1,n::text,'https://www.stats.gov.cn/'||n,'stats.zxfb.detail','' FROM generate_series(1,5) n ORDER BY n;
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,published_at)
            SELECT id,update_time,'stats.zxfb',2,fetch_url,t,b,'success',timestamptz '2026-01-01 00:00+08'
            FROM data_detail JOIN (VALUES (1,'市场','a'),(2,'b','市场'),(3,'市','场'),(4,'市场','市场'),(5,'市场','c')) v(n,t,b)
              ON id=n ORDER BY id;
            UPDATE processed_article SET published_at=NULL WHERE detail_id=5;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        async Task<PageResponse<ArticleView>> ReadAsync(string term, int page) =>
            (await client.GetFromJsonAsync<PageResponse<ArticleView>>(
                $"/api/articles?publishedFrom=2026-01-01&publishedTo=2026-03-31&pageSize=2&page={page}&q={Uri.EscapeDataString(term)}", ct))!;
        var first = await ReadAsync("市场", 1);
        var second = await ReadAsync("市场", 2);
        Assert.AreEqual(3L, first.Total);
        Assert.AreEqual(first.Total, second.Total);
        var hits = first.Items.Concat(second.Items).ToArray();
        CollectionAssert.AreEqual(new long[] { 4, 2, 1 }, hits.Select(a => a.DetailId).ToArray());
        Assert.IsTrue(hits.All(a => a.MatchContext == "市场"));
        Assert.AreEqual(4L, (await ReadAsync("市", 1)).Total);
        Assert.AreEqual(0L, (await ReadAsync("场市", 1)).Total);
    });
}
