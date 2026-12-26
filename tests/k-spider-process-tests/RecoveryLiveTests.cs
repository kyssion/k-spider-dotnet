using System.Security.Cryptography;
using System.Text;
using HtmlAgilityPack;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>锁定优化前版本 2 的完整标题、段落换行和正文。摘要分隔符使用解析器已拒绝的空字符。</summary>
    [TestMethod]
    [DataRow("stats.zxfb", "stats_policy", "CA064589DC398AED42F827A412CFCB18C8E21D7621EC3A0E867A4CAD1987F711")]
    [DataRow("csrc.news", "csrc_policy", "BA0000F9E2693E5434B47CEC6FD078E83596905753A6224B7120B3E8C3215E0E")]
    [DataRow("ths.today", "ths_article", "3E46FBFE7679016A27F6F262464683151BB579750D772B421CC3F604F2753FD8")]
    [DataRow("nbd.news", "nbd_article", "DFC537F8BBEF24BE9186BB2D830C641C2D4D6194F11F7DE636F791D81BE043D8")]
    [DataRow("sina.finance", "sina_article", "D1C54484B0A21126FDEAF1C9F67FD6C5CE5E8A552E689740FFF7A3AF1FF8DD0C")]
    public void ArticleTextMatchesVersionTwo(string code, string name, string digest)
    {
        // 保留新浪旧版全文摘要，明确锁定升级前的对照结果。
        var parser = ArticleParser.All.Single(p => p.Code == code);
        var result = (code == "sina.finance" ? parser with { Version = 2 } : parser).Parse(Fixture(name));
        Assert.IsNotNull(result);
        var bytes = Encoding.UTF8.GetBytes(result.Value.Title + '\0' + result.Value.Body);
        Assert.AreEqual(digest, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>用同篇长文派生连续隐藏节点、实体编码和大量不同样式。跨越复用上限后仍按原声明优先级判定。</summary>
    [TestMethod]
    public void HiddenSiblingsAndRepeatedStylesKeepOrder()
    {
        var parser = ArticleParser.All.Single(p => p.Code == "stats.zxfb");
        var doc = new HtmlDocument();
        doc.LoadHtml(Encoding.UTF8.GetString(Fixture("stats_policy")));
        var body = doc.DocumentNode.SelectSingleNode(parser.BodyPath);
        var markup = new StringBuilder("<p>起点&amp;正文</p>");
        for (var i = 0; i < 300; i++)
        {
            markup.Append(System.FormattableString.Invariant(
                $"<div style='margin:{i}px;display:no&#110;e!important;display:block'><span hidden>内部</span>忽略</div>"));
        }
        markup.Append("<span hidden>忽略</span><template>忽略</template><span style='visibility:collapse'>忽略</span>");
        markup.Append("<p style='display:none;DISPLAY:block'>末尾</p>");
        body.InnerHtml = markup.ToString();
        var content = Encoding.UTF8.GetBytes(doc.DocumentNode.OuterHtml);
        var result = parser.Parse(content);
        Assert.IsNotNull(result);
        Assert.AreEqual("起点&正文\n末尾", result.Value.Body);
    }

    /// <summary>仅锁文章结果，详情仍可领取。空闲名额给新输入，持锁者不计错且释放后可重试。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task LockedResultLeavesHealthyWork() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(new NpgsqlConnectionStringBuilder(connection) { CommandTimeout = 2 }.ConnectionString);
        await store.RunAsync(new BatchOptions(1, 1, 1), default);
        await QueryAsync(db, "UPDATE processed_article SET next_retry_at=now()-interval '1 minute' WHERE detail_id=1");
        await using var block = await db.BeginTransactionAsync();
        await QueryAsync(db, "SELECT id FROM processed_article WHERE detail_id=1 FOR UPDATE");
        for (var pass = 1; pass <= 2; pass++)
        {
            await store.RunCycleAsync(8, default);
            Assert.AreEqual(4L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE status='success'"));
            Assert.AreEqual(1, await QueryAsync(db, "SELECT fail_count FROM processed_article WHERE detail_id=1"));
            Assert.AreEqual((long)pass, await QueryAsync(db, "SELECT count(*) FROM sys_article_job WHERE kind='incremental' AND pending_count=1"));
            Assert.AreEqual(0L, await QueryAsync(db, "SELECT count(*) FROM sys_article_fault"));
        }
        await block.CommitAsync();
        await store.RunCycleAsync(1, default);
        Assert.AreEqual(2, await QueryAsync(db, "SELECT fail_count FROM processed_article WHERE detail_id=1"));
        Assert.AreEqual(0L, await QueryAsync(db, "SELECT pending_count FROM sys_article_job ORDER BY id DESC LIMIT 1"));
    });

    /// <summary>已换版的队首结果被锁时，批量一仍可取同类的下一篇。补偿不得改写原文字节。</summary>
    [TestMethod]
    [TestCategory("Live")]
    public Task UpgradeUsesBoundedBatches() => WithQueueAsync(async (db, connection) =>
    {
        var store = new ArticleRepository(new NpgsqlConnectionStringBuilder(connection) { CommandTimeout = 2 }.ConnectionString);
        await store.RunAsync(new BatchOptions(8, 1, 8), default);
        await QueryAsync(db, "UPDATE processed_article SET parser_version=1 WHERE detail_id>=5");
        await using var block = await db.BeginTransactionAsync();
        await QueryAsync(db, "SELECT id FROM processed_article WHERE detail_id=5 FOR UPDATE");
        await store.RunCycleAsync(1, default);
        Assert.AreEqual(6L, await QueryAsync(db, "SELECT detail_id FROM processed_article WHERE parser_version=2 AND status='success'"));
        Assert.AreEqual(3L, await QueryAsync(db, "SELECT pending_count FROM sys_article_job ORDER BY id DESC LIMIT 1"));
        await block.CommitAsync();
        await store.RunCycleAsync(3, default);
        Assert.AreEqual(4L, await QueryAsync(db, "SELECT count(*) FROM processed_article WHERE parser_version=2 AND status='success'"));
        CollectionAssert.AreEqual(Fixture("stats_policy"), (byte[])(await QueryAsync(db, "SELECT raw FROM data_detail WHERE id=5"))!);
    });

    /// <summary>按真实响应的正文路径派生隐藏祖先与混合段落。显式隐藏不得污染标题或让空正文成为成功文章。</summary>
    [TestMethod]
    [DataRow("stats.zxfb", "stats_policy")]
    [DataRow("sina.finance", "sina_article")]
    [DataRow("nbd.news", "nbd_article")]
    [DataRow("csrc.news", "csrc_policy")]
    [DataRow("ths.today", "ths_article")]
    public void HiddenTextIsExcluded(string code, string name)
    {
        var parser = ArticleParser.All.Single(p => p.Code == code);
        var doc = new HtmlDocument();
        doc.LoadHtml(Encoding.UTF8.GetString(Fixture(name)));
        var body = doc.DocumentNode.SelectSingleNode(parser.BodyPath);
        var original = parser.Parse(Fixture(name));
        Assert.IsNotNull(original);
        byte[] Html() => Encoding.UTF8.GetBytes(doc.DocumentNode.OuterHtml);
        body.PrependChild(HtmlNode.CreateNode("<div hidden><p>隐藏段落</p></div>"));
        body.PrependChild(HtmlNode.CreateNode("<span style='color:red; DISPLAY : none !important'>隐藏标记</span>"));
        body.PrependChild(HtmlNode.CreateNode("<p style='visibility: hidden'>不可见</p>"));
        doc.DocumentNode.SelectSingleNode("//body").PrependChild(HtmlNode.CreateNode("<h1 hidden>隐藏标题</h1>"));
        Assert.AreEqual(original, parser.Parse(Html()));
        body.PrependChild(HtmlNode.CreateNode("<span style='display:none;display:inline'>可见对照</span>"));
        var visible = parser.Parse(Html());
        Assert.IsNotNull(visible);
        Assert.Contains("可见对照", visible.Value.Body);
        // 统计局原文同时有桌面和移动正文。首份隐藏时仍应选中另一份，全部隐藏才是空正文。
        var containers = doc.DocumentNode.SelectNodes(parser.BodyPath);
        if (code == "stats.zxfb")
        {
            Assert.AreEqual(2, containers.Count);
            body.SetAttributeValue("hidden", "hidden");
            containers[1].PrependChild(HtmlNode.CreateNode("<p>备用正文</p>"));
            var fallback = parser.Parse(Html());
            Assert.IsNotNull(fallback);
            Assert.Contains("备用正文", fallback.Value.Body);
        }
        foreach (var candidate in containers)
        {
            candidate.SetAttributeValue("hidden", "hidden");
        }
        Assert.IsNull(parser.Parse(Html()));
        foreach (var candidate in containers)
        {
            candidate.Attributes.Remove("hidden");
            candidate.ParentNode.SetAttributeValue("style", "display:none");
        }
        Assert.IsNull(parser.Parse(Html()));
        Assert.AreEqual(code == "sina.finance" ? 3 : 2, parser.Version);
    }
}
