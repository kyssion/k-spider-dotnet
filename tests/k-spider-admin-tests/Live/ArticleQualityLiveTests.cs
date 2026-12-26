using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>二十个非负耗时的离散 P95 应是第十九个。负差仍可读，无文章、旧稿与错误配对均不得混入耗时。</summary>
    [TestMethod]
    public Task ChannelArticleQualityUsesCurrentInputsAndIndependentCounts() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('质量','quality');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
            SELECT 1,'渠道'||i,'s','d' FROM generate_series(1,4) i;
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,exec_status)
            VALUES (1,'a','s','a','d','success'),(1,'b','s','b','d','success'),(1,'c','s','c','d','failed'),
                   (2,'d','s','d','d','success'),(4,'e','s','e','d','success');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,exec_status)
            SELECT 1,CASE WHEN i=22 THEN 2 ELSE 1 END,'k'||i,
                CASE WHEN i=27 THEN 'https://newsinfo.eastmoney.com/' ELSE 'https://www.stats.gov.cn/' END||i,
                'web.html.detail','raw',CASE WHEN i=28 THEN 'failed' ELSE 'success' END
            FROM generate_series(1,28) i ORDER BY i;
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,exec_status)
            VALUES (2,4,'d','https://www.stats.gov.cn/d','web.html.detail','d','success'),
                   (4,5,'e','https://www.stats.gov.cn/e','web.html.detail','e','success');
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,
                                          title,body,status,update_time)
            SELECT id,CASE WHEN id=24 THEN update_time-interval '1 second' ELSE update_time END,
                CASE WHEN id=27 THEN 'eastmoney.news' ELSE 'stats.zxfb' END,
                CASE WHEN id IN (25,27) THEN 1 ELSE 2 END,
                CASE WHEN id=26 THEN fetch_url||'old' ELSE fetch_url END,
                '题','文','success',update_time+CASE WHEN id=21 THEN -1 WHEN id=30 THEN 0 ELSE id END * interval '1 second'
            FROM data_detail WHERE id NOT IN (22,23,29);
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,
                                          status,fail_count,next_retry_at,last_error)
            SELECT id,update_time,'stats.zxfb',2,fetch_url,'failed',1,now(),'缺正文' FROM data_detail WHERE id=22;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        const string path = "/api/operations/article-quality";
        var rows = await client.GetFromJsonAsync<JsonElement[]>(path, ct);
        Assert.IsNotNull(rows);
        Assert.HasCount(4, rows);
        long Count(int i, string key) => rows[i].GetProperty(key).GetInt64();
        for (var i = 0; i < rows.Length; i++)
        {
            Assert.AreEqual(i + 1L, Count(i, "channelId"));
            Assert.AreEqual(Count(i, "details"), Count(i, "readable") + Count(i, "failed") + Count(i, "waiting") + Count(i, "unsupported"));
        }
        Assert.AreEqual("渠道1", rows[0].GetProperty("name").GetString());
        Assert.AreEqual(3L, Count(0, "sources"));
        Assert.AreEqual(1L, Count(0, "sourceFailures"));
        Assert.AreEqual(27L, Count(0, "details"));
        Assert.AreEqual(21L, Count(0, "readable"));
        Assert.AreEqual(1L, Count(0, "failed"));
        Assert.AreEqual(4L, Count(0, "waiting"));
        Assert.AreEqual(1L, Count(0, "unsupported"));
        Assert.AreEqual(21m / 27, rows[0].GetProperty("readableRate").GetDecimal());
        Assert.AreEqual(19000L, Count(0, "lagP95Ms"));
        Assert.AreEqual(2L, Count(0, "sampleSourceId"));
        Assert.AreEqual(22L, Count(0, "sampleDetailId"));
        Assert.AreEqual(0m, rows[1].GetProperty("readableRate").GetDecimal());
        Assert.AreEqual(JsonValueKind.Null, rows[1].GetProperty("lagP95Ms").ValueKind);
        Assert.AreEqual(0L, Count(2, "sources"));
        Assert.AreEqual(JsonValueKind.Null, rows[2].GetProperty("readableRate").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, rows[2].GetProperty("lagP95Ms").ValueKind);
        Assert.AreEqual(0L, Count(3, "lagP95Ms"));
        Assert.AreEqual(JsonValueKind.Null, rows[3].GetProperty("sampleSourceId").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, rows[3].GetProperty("sampleDetailId").ValueKind);
    });
}
