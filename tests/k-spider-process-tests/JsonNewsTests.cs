using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Process.Tests;

/// <summary>用首尾段落和稿号锁定免费整稿，重放不得信任历史采集状态。</summary>
[TestClass]
public sealed class JsonNewsTests
{
    [TestMethod]
    [DataRow("wscn.article", "wscn_article_detail", "https://api-one-wscn.awtmt.com/apiv1/content/articles/3782700?extract=0",
        "“用户日增速10%”！23岁天才辍学生造出Meta Muse最大劲敌，14人团队撑起671亿估值", "个人AI代理赛道正在跑出一匹速度惊人的黑马。", "据此投资，责任自负。")]
    [DataRow("eastmoney.news", "df_article_real", "https://newsinfo.eastmoney.com/kuaixun/v2/api/article/202609183878840472?guid=1789753920000",
        "美股三大指数小幅走低 欧股三大指数均跌超1% 比特币回升至8万美元", "美东时间周五，美股三大指数小幅走低。", "了26%的AI研发工作。")]
    public void ExtractsOnlyMatchingArticle(string code, string file, string url, string title, string first, string last)
    {
        var parser = ArticleParser.All.Single(p => p.Code == code);
        var raw = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", file + ".json"));
        var article = parser.Parse(raw, url);
        Assert.IsNotNull(article);
        Assert.AreEqual(title, article.Value.Title);
        Assert.AreEqual(code == "wscn.article" ? new DateTime(2026, 9, 29, 4, 9, 50, DateTimeKind.Utc)
            : new DateTime(2026, 9, 18, 17, 9, 8, DateTimeKind.Utc), article.Value.PublishedAt);
        Assert.StartsWith(first, article.Value.Body);
        Assert.EndsWith(last, article.Value.Body);
        Assert.DoesNotContain("<img", article.Value.Body);
        Assert.IsNull(parser.Parse(raw));
        Assert.IsNull(parser.Parse(raw, url.Replace("https://", "http://", StringComparison.Ordinal)));
        Assert.IsNull(parser.Parse(raw[..^10], url));
    }

    [TestMethod]
    public void IgnoresPaidPreviewEvenAtMatchingAddress()
    {
        var parser = ArticleParser.All.Single(p => p.Code == "wscn.article");
        var raw = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wscn_article_detail_paid.json"));
        Assert.IsNull(parser.Parse(raw, "https://api-one-wscn.awtmt.com/apiv1/content/articles/3782635?extract=0"));
    }
}
