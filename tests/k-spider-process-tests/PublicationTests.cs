using System.Globalization;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Process.Tests;

public sealed partial class ArticleTests
{
    /// <summary>同站有修改时间或多份元数据，逐一用源站发布时间的 UTC 值断言。</summary>
    [TestMethod]
    [DataRow("stats.zxfb", "stats_policy", "2026-09-30T01:30:00Z")]
    [DataRow("sina.finance", "sina_article_rich", "2026-09-28T15:20:25Z")]
    [DataRow("csrc.news", "csrc_policy", "2026-09-07T11:44:01Z")]
    [DataRow("ths.today", "ths_article", "2026-09-30T05:10:01Z")]
    [DataRow("nbd.news", "nbd_article", "2026-09-29T14:44:43Z")]
    public void PublicationUsesSourceMetadata(string code, string file, string expected)
    {
        var article = ArticleParser.All.Single(p => p.Code == code).Parse(RegisteredInput(file));
        Assert.AreEqual(DateTime.Parse(expected, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), article?.PublishedAt);
        Assert.AreEqual(DateTimeKind.Utc, article?.PublishedAt?.Kind);
    }

    /// <summary>其他日期线索不得替代错误发布时间，正文仍可阅读。</summary>
    [TestMethod]
    public void InvalidPublicationRemainsUnknown()
    {
        var raw = Encoding.UTF8.GetString(Fixture("stats_policy")).Replace("2026/09/30 09:30", "2026/02/30 09:30", StringComparison.Ordinal);
        var article = ArticleParser.All.Single(p => p.Code == "stats.zxfb").Parse(Encoding.UTF8.GetBytes(raw));
        Assert.IsNotNull(article);
        Assert.IsNull(article.Value.PublishedAt);
    }
}
