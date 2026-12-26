using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>按首页真实信封核对可发现的稿件，负例只改变登记样本中指定的字段。</summary>
[TestClass]
public sealed class JsonNewsTests
{
    internal static byte[] Fixture(string file) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", file + ".json"));

    internal static byte[] Page(string name) => Fixture(name == "wscn" ? "wscn_article_list_page1" : "df_list_344");
    internal static byte[] Article(string name) => Fixture(name == "wscn" ? "wscn_article_detail" : "df_article_real");

    [TestMethod]
    [DataRow("wscn", 28, 10, "https://api-one-wscn.awtmt.com/apiv1/content/articles/3782700?extract=0")]
    [DataRow("eastmoney", 20, 20, "https://newsinfo.eastmoney.com/kuaixun/v2/api/article/202609183878840472")]
    public void ListingAndDetailShareIdentity(string name, int count, int unique, string url)
    {
        var execution = RuleTests.Preset(name);
        var rule = execution.Crawl!;
        var registry = new ChannelBindings(AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly));
        var list = registry.Rules(execution.SourceAdapter);
        var detail = registry.Rules(execution.DetailAdapter);
        var page = Page(name);
        var rows = list.Read(page, rule, rule.Page(1)).ToArray();
        Assert.HasCount(count, rows);
        Assert.AreEqual(unique, rows.Select(x => x.Address).Distinct().Count());
        foreach (var row in rows)
        {
            Assert.IsTrue(page.AsSpan().IndexOf(row.Raw) >= 0);
            Assert.AreEqual(rule.DetailHost, row.Address.Host);
        }
        var match = rows.First(r => r.Address.AbsoluteUri == url);
        var address = list.Resolve(match.Raw, rule);
        if (name == "eastmoney")
        {
            Assert.AreEqual(url, address.GetLeftPart(UriPartial.Path));
            Assert.MatchesRegex(@"^\?guid=\d{13}$", address.Query);
        }
        else
        {
            Assert.AreEqual(url, address.AbsoluteUri);
        }
        var article = Article(name);
        detail.ValidateAt(article, rule.DetailPath, address);
        var other = rows.First(r => r.Address != match.Address);
        Assert.ThrowsExactly<InvalidDataException>(() => detail.ValidateAt(article, rule.DetailPath, other.Address));
        var invalid = JsonNode.Parse(article)!;
        invalid["data"]![name == "wscn" ? "content" : "Art_Content"] = "<script>不可见</script><p hidden>隐藏</p>";
        Assert.ThrowsExactly<InvalidDataException>(() => detail.ValidateAt(JsonSerializer.SerializeToUtf8Bytes(invalid), rule.DetailPath, address));
        invalid = JsonNode.Parse(article)!;
        invalid[name == "wscn" ? "code" : "errorcode"] = -1;
        Assert.ThrowsExactly<InvalidDataException>(() => detail.ValidateAt(JsonSerializer.SerializeToUtf8Bytes(invalid), rule.DetailPath, address));
        var blocked = JsonNode.Parse(page)!;
        blocked["code"] = "0";
        Assert.ThrowsExactly<HttpRequestException>(() => list.Read(JsonSerializer.SerializeToUtf8Bytes(blocked), rule, rule.Page(1)).ToArray());
        var duplicate = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(article).Insert(1, "\"data\":null,"));
        Assert.ThrowsExactly<InvalidDataException>(() => detail.ValidateAt(duplicate, rule.DetailPath, address));
    }

    /// <summary>付费预览已有可读段落，不能靠正文是否为空来判定授权。</summary>
    [TestMethod]
    public void PaidArticleCannotBeDiscoveredRetriedOrStored()
    {
        var preset = RuleTests.Preset("wscn");
        var rule = preset.Crawl!;
        var registry = new ChannelBindings(AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly));
        var list = registry.Rules(preset.SourceAdapter);
        var page = Page("wscn");
        var address = new Uri("https://api-one-wscn.awtmt.com/apiv1/content/articles/3782635?extract=0");
        Assert.IsFalse(list.Read(page, rule, rule.Page(1)).Any(r => r.Address == address));
        var paid = JsonElement.Parse(page).GetProperty("data").GetProperty("items").EnumerateArray()
            .First(x => x.GetProperty("id").GetInt64() == 3782635);
        Assert.ThrowsExactly<InvalidDataException>(() => list.Resolve(Encoding.UTF8.GetBytes(paid.GetRawText()), rule));
        var parser = registry.Rules(preset.DetailAdapter);
        Assert.ThrowsExactly<InvalidDataException>(() => parser.ValidateAt(Fixture("wscn_article_detail_paid"), rule.DetailPath, address));
    }
}
