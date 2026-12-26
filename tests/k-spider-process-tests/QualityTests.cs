using System.Security.Cryptography;
using System.Text;
using HtmlAgilityPack;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>按登记原文核对时间出处和实质段落。时间仅用于人工溯源，不以采集时间补缺。</summary>
    [TestMethod]
    [DataRow("stats.zxfb", "stats_policy", "PubDate\" content=\"2026/09/30 09:30", "国家统计局服务业调查中心", "均为季节调整后的数据。")]
    [DataRow("csrc.news", "csrc_policy", "PubDate\" content=\"2026-09-07 19:44:01", "2026年9月7日，中国证监会主席", "促进双向投资等议题交换了意见。")]
    [DataRow("ths.today", "ths_article", ">2026-09-30 13:10:01</span>", "下调抵押补充贷款", "持续推动中国经济实现质的有效提升和量的合理增长。")]
    [DataRow("nbd.news", "nbd_article", "\"pubDate\": \"2026-09-29T22:44:43\"", "每经记者｜张怀水", "据此操作，风险自担。")]
    [DataRow("sina.finance", "sina_article", "article:published_time\" content=\"2026-09-29T00:34:03+08:00", "专题：聚焦美股2026年第二季度财报", "未来需求预期上修的重要来源。”")]
    [DataRow("sina.finance", "sina_article_rich", "article:published_time\" content=\"2026-09-28T23:20:25+08:00", "奥多比数据分析部门预计", "覆盖 18 个产品大类。")]
    public void PublishedClueAndParagraphsBelongToSameInput(string code, string file, string clue, string first, string last)
    {
        var raw = RegisteredInput(file);
        Assert.Contains(clue, Encoding.UTF8.GetString(raw));
        var article = ArticleParser.All.Single(p => p.Code == code).Parse(raw);
        Assert.IsNotNull(article);
        Assert.StartsWith(first, article.Value.Body);
        Assert.EndsWith(last, article.Value.Body);
    }

    private static byte[] RegisteredInput(string file) => file == "sina_article_rich"
        ? File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "sina_article_detail_rich.html"))
        : Fixture(file);

    /// <summary>除指定推广和署名区外，核对两篇文章全部标题、换行与段落，避免连带删掉末段。</summary>
    [TestMethod]
    [DataRow("sina_article", "财报前夕，美光“超级多头”重申2000美元目标价", "7096F03F1452FA939AFAA77E8B034878A6434FA63E8E7B38F9E69CA9FF66214C")]
    [DataRow("sina_article_rich", "奥多比预测今年美国假日季线上购物将创历史新高", "B0F1F9285EC05E0ABB29941644A770FEA001E944255416D683E9BAF5E15EDECD")]
    public void SinaVersionThreePreservesArticle(string file, string title, string digest)
    {
        var parser = ArticleParser.All.Single(p => p.Code == "sina.finance");
        Assert.AreEqual(3, parser.Version);
        var raw = RegisteredInput(file);
        var previous = (parser with { Version = 2 }).Parse(raw);
        Assert.IsNotNull(previous);
        Assert.Contains("新浪财经APP", previous.Value.Body);
        Assert.Contains("责任编辑", previous.Value.Body);
        var current = parser.Parse(raw);
        Assert.IsNotNull(current);
        Assert.AreEqual(title, current.Value.Title);
        Assert.DoesNotContain("新浪财经APP", current.Value.Body);
        Assert.DoesNotContain("责任编辑", current.Value.Body);
        var bytes = Encoding.UTF8.GetBytes(current.Value.Title + '\0' + current.Value.Body);
        Assert.AreEqual(digest, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>以原稿派生只剩推广和责任编辑的缺稿页，再加入同名文字，隔离类名与子串语义。</summary>
    [TestMethod]
    public void SinaRejectsPromotionAloneAndKeepsOrdinaryMentions()
    {
        var parser = ArticleParser.All.Single(p => p.Code == "sina.finance");
        var doc = new HtmlDocument();
        doc.LoadHtml(Encoding.UTF8.GetString(Fixture("sina_article")));
        var content = doc.DocumentNode.SelectSingleNode(parser.BodyPath);
        var promo = content.SelectSingleNode(".//*[contains(@class,'appendQr_wrap')]");
        var editor = content.SelectSingleNode(".//*[@class='article-editor']");
        content.InnerHtml = promo.OuterHtml + editor.OuterHtml;
        byte[] Html() => Encoding.UTF8.GetBytes(doc.DocumentNode.OuterHtml);
        Assert.IsNull(parser.Parse(Html()));
        const string quote = "责任编辑在文中提及新浪财经APP。";
        content.AppendChild(HtmlNode.CreateNode($"<p class='article-editorial appendQr_wrapper'>{quote}</p>"));
        Assert.AreEqual(quote, parser.Parse(Html())?.Body);
    }

    /// <summary>只改变解析版本，保留旧结果的地址与输入时间。周期重算和指定区间重放均不能改动原文。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task SinaUpgradeAndReplayPreserveSource() => WithQueueAsync(async (db, connection) =>
    {
        var parser = ArticleParser.All.Single(p => p.Code == "sina.finance");
        var raw = Fixture("sina_article");
        var old = (parser with { Version = 2 }).Parse(raw)!.Value;
        var article = parser.Parse(raw)!.Value;
        await using var seed = new NpgsqlCommand("""
            -- 队列夹具还含七条未加工输入。让本例只登记目标原文，避免把新稿的优先轮次误判为换版失败。
            UPDATE data_detail SET adapter='unregistered.detail' WHERE id<>1;
            UPDATE data_detail SET adapter='web.html.detail',
                fetch_url='https://finance.sina.com.cn/stock/usstock/c/2026-09-29/doc-initmeav9622448.shtml' WHERE id=1;
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status)
            SELECT id,update_time,'sina.finance',2,fetch_url,@title,@body,'success' FROM data_detail WHERE id=1
            """, db);
        seed.Parameters.AddWithValue("title", old.Title);
        seed.Parameters.AddWithValue("body", old.Body);
        await seed.ExecuteNonQueryAsync();
        var stamp = await QueryAsync(db, "SELECT update_time FROM data_detail WHERE id=1");
        var repository = new ArticleRepository(connection);
        await repository.RunCycleAsync(1, default);
        async Task CheckAsync()
        {
            await using var check = new NpgsqlCommand("""
                SELECT count(*) FROM processed_article a JOIN data_detail d ON d.id=a.detail_id
                WHERE a.id=1 AND a.detail_id=1 AND a.parser_code='sina.finance' AND a.parser_version=3
                    AND a.published_at=timestamptz '2026-09-29 00:34:03+08' AND a.status='success' AND a.fail_count=0 AND a.title=@title AND a.body=@body
                    AND a.source_url=d.fetch_url AND a.input_update_time=d.update_time AND d.raw=@raw
                """, db);
            check.Parameters.AddWithValue("title", article.Title);
            check.Parameters.AddWithValue("body", article.Body);
            check.Parameters.AddWithValue("raw", raw);
            Assert.AreEqual(1L, await check.ExecuteScalarAsync());
            Assert.AreEqual(stamp, await QueryAsync(db, "SELECT update_time FROM data_detail WHERE id=1"));
            Assert.AreEqual(1L, await QueryAsync(db, "SELECT count(*) FROM processed_article"));
        }
        await CheckAsync();
        // 同版本旧稿升级基线后仍为空，只有显式重放补齐。
        await QueryAsync(db, "UPDATE processed_article SET published_at=NULL WHERE id=1");
        await repository.RunCycleAsync(1, default);
        Assert.AreEqual(1L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE published_at IS NULL"));
        Assert.AreEqual((1, 0, 1L), await repository.RunAsync(new BatchOptions(1, 1, 1), default));
        await CheckAsync();
    });
}
