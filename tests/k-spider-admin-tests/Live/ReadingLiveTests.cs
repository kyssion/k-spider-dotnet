using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    private static readonly string[] InvalidRanges = ["publishedFrom=2026-02-29", "publishedTo=2026-9-1",
        "publishedFrom=2026-09-03&publishedTo=2026-09-02", "publishedFrom=0001-01-01"];

    /// <summary>从有正文的旧结构连跑两次业务基线。原有文章可继续查询，不以最近加工时间伪造发布时间。</summary>
    [TestMethod]
    public Task PublicationUpgradePreservesExistingResults() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            ALTER TABLE processed_article DROP COLUMN published_at;
            INSERT INTO channel_category(name,path) VALUES ('旧渠道','old');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'旧渠道','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter) VALUES (1,'k','s','a','d');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            VALUES (1,1,'k','https://www.stats.gov.cn/','stats.zxfb.detail','d');
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status)
            SELECT id,update_time,'stats.zxfb',2,fetch_url,'旧稿','保留原文','success' FROM data_detail;
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        sql.CommandText = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "001_business_tables.sql"), ct);
        await sql.ExecuteNonQueryAsync(ct);
        await sql.ExecuteNonQueryAsync(ct);
        var item = await client.GetFromJsonAsync<ArticleView>("/api/articles/1", ct);
        Assert.IsNotNull(item);
        Assert.AreEqual("保留原文", item.Body);
        Assert.AreEqual("current", item.InputState);
        Assert.IsNull(item.PublishedAt);
    });

    /// <summary>覆盖东八区零点、日末、次日及无时间旧稿。片段必须来自同一行，百分号和下划线均按原字面定位。</summary>
    [TestMethod]
    public Task PublicationFilterAndContextRespectPageAndLiteralText() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('阅读','read');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'阅读','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter) VALUES (1,'a','s','a','d');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            SELECT 1,1,i::text,'https://www.stats.gov.cn/','stats.zxfb.detail','d' FROM generate_series(1,5) i;
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,published_at)
            SELECT id,update_time,'stats.zxfb',2,fetch_url,CASE WHEN id=3 THEN '标题A_%' ELSE '标题' END,
                repeat('文',100)||'a_%'||repeat('末',100),'success',
                CASE id WHEN 1 THEN '2026-09-01 15:59:59+00'::timestamptz WHEN 2 THEN '2026-09-01 16:00+00'
                WHEN 3 THEN '2026-09-02 15:59:59.999999+00' WHEN 4 THEN '2026-09-02 16:00+00' END
            FROM data_detail ORDER BY id;
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        const string path = "/api/articles?status=success&channelId=1&q=a_%25";
        const string day = path + "&publishedFrom=2026-09-02&publishedTo=2026-09-02&pageSize=1";
        async Task<PageResponse<ArticleView>> Page(string url) => (await client.GetFromJsonAsync<PageResponse<ArticleView>>(url, ct))!;
        Assert.AreEqual(5L, (await Page(path)).Total);
        // 极值不能在 UTC 换算或推算次日时溢出，范围再宽也要排除未知时间。
        Assert.AreEqual(4L, (await Page(path + "&publishedFrom=0002-01-01&publishedTo=9999-12-31")).Total);
        Assert.AreEqual(3L, (await Page(path + "&publishedTo=2026-09-02")).Total);
        Assert.AreEqual(3L, (await Page(path + "&publishedFrom=2026-09-02")).Total);
        var first = await Page(day);
        Assert.AreEqual(2L, first.Total);
        Assert.AreEqual("标题A_%", first.Items.Single().MatchContext);
        var second = (await Page(day + "&page=2")).Items.Single();
        Assert.AreEqual(2L, second.Id);
        Assert.IsNull(second.Body);
        Assert.AreEqual(new string('文', 40) + "a_%" + new string('末', 40), second.MatchContext);
        Assert.AreEqual(new DateTime(2026, 9, 1, 16, 0, 0, DateTimeKind.Utc), second.PublishedAt);
        Assert.AreEqual(2L, (await Page(day + "&page=3")).Total);
        var single = await client.GetFromJsonAsync<ArticleView>("/api/articles/2", ct);
        Assert.AreEqual(second.PublishedAt, single!.PublishedAt);
        Assert.IsNull(single.MatchContext);
        Assert.IsNull((await Page("/api/articles")).Items[0].PublishedAt);
        foreach (var invalid in InvalidRanges)
        {
            using var response = await client.GetAsync(path + "&" + invalid, ct);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        }
    });
}
