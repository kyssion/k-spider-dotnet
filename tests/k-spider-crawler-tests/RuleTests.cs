using System.Net;
using System.Text;
using System.Text.Json;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>复用 TestData/README.md 登记的两页新浪滚动稿与统计局列表、详情原文。</summary>
[TestClass]
public sealed class RuleTests
{
    internal static byte[] Sina(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"sina_article_{name}"));

    internal static readonly CrawlRule Mixed = new(
        "https://feed.mix.sina.com.cn/api/roll/get?pageid=153&lid=2516&k=&num=50&page=1",
        "$.result.data", "url", "#artibody", DetailHost: "finance.sina.com.cn",
        PageUrl: "https://feed.mix.sina.com.cn/api/roll/get?pageid=153&lid=2516&k=&num=50&page={page}",
        MaxPages: 2, BatchLimit: 1);

    [TestMethod]
    public void StatsPresetPreservesExistingKeysAndRecoversTargets()
    {
        var registry = AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly);
        var rule = new CrawlRule(ReleaseList.Home.AbsoluteUri, "div.list-content ul li", "a", "div.trs_editor_view");
        var page = ReleaseTests.Fixture("list");
        var bindings = new ChannelBindings(registry);
        var parser = bindings.Rules("stats.zxfb.list");
        var rows = parser.Read(page, rule, rule.Page(1)).ToList();
        var original = new ReleaseParser().ReadList(page);
        Assert.HasCount(15, rows);
        for (var i = 0; i < rows.Count; i++)
        {
            Assert.AreEqual(original[i].Address, rows[i].Address);
            Assert.AreEqual(original[i].Address, parser.Resolve(rows[i].Raw, rule));
            CollectionAssert.AreEqual(original[i].Raw, rows[i].Raw);
        }
        bindings.Rules("stats.zxfb.detail").Validate(ReleaseTests.Fixture("detail"), rule.DetailPath);
        var html = bindings.Rules("web.html.list");
        var links = rule with { ItemPath = ".list-content li a.fl", LinkPath = "." };
        var row = html.Read(page, links, links.Page(1)).First();
        Assert.AreEqual(original[0].Address, html.Resolve(row.Raw, links));
        Assert.IsEmpty(html.Read(page, links with { DetailHost = "example.org" }, links.Page(1)));
        Assert.ThrowsExactly<InvalidDataException>(() => html.Validate(page, rule.DetailPath));
    }

    [TestMethod]
    public void MixedRulesPreserveRawJsonAndCheckNonEmptyDetail()
    {
        var bindings = new ChannelBindings(AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly));
        var parser = bindings.Rules("web.json.list");
        var raw = Sina("roll_page1.json");
        var rows = parser.Read(raw, Mixed, Mixed.Page(1)).ToList();
        Assert.HasCount(50, rows);
        using var json = JsonDocument.Parse(raw);
        var first = json.RootElement.GetProperty("result").GetProperty("data")[0];
        Assert.AreEqual(first.GetRawText(), Encoding.UTF8.GetString(rows[0].Raw));
        Assert.AreEqual(first.GetProperty("url").GetString(), parser.Resolve(rows[0].Raw, Mixed).AbsoluteUri);
        Assert.IsEmpty(parser.Read(raw, Mixed with { DetailHost = null }, Mixed.Page(1)));
        var validator = bindings.Rules("web.json.detail");
        validator.Validate(raw, "$.result.data.0.url");
        validator.Validate(raw, "result.status.code");
        Assert.ThrowsExactly<InvalidDataException>(() => validator.Validate(raw, "$.result.top"));
        Assert.ThrowsExactly<InvalidDataException>(() => validator.Validate(raw, "$.result.data.50.url"));
        Assert.ThrowsExactly<InvalidDataException>(() => validator.Validate(ReleaseTests.Fixture("list"), "$"));
        bindings.Rules("web.html.detail").Validate(Sina("detail.html"), Mixed.DetailPath);
    }

    [TestMethod]
    public void JsonDetailValidatesOriginalArticleContentWithoutParsingEmbeddedHtml()
    {
        // 复用 TestData/README.md 登记的华尔街见闻免费长文详情，正文值为 HTML 字符串。
        var article = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wscn_article_detail.json"));
        var parser = new ChannelBindings(AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly)).Rules("web.json.detail");
        parser.Validate(article, "$.data.content");
        Assert.ThrowsExactly<InvalidDataException>(() => parser.Validate(article, "$.data.content.text"));
        parser.Validate(article, "data.audio_uri");
        Assert.ThrowsExactly<InvalidDataException>(() => parser.Validate(article, "data.source_uri"));
    }

    [TestMethod]
    public async Task RegistrationAndGatewayShareDeploymentLimits()
    {
        var registry = AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly);
        var domains = new CrawlDomains(["finance.sina.com.cn"]);
        var capabilities = new CrawlerRegistration(registry, domains).CreateMessage().Register.AdapterCapabilities;
        Assert.AreEqual(1u, capabilities.ExecutionVersion);
        Assert.AreEqual("finance.sina.com.cn", capabilities.AllowedHosts.Single());
        Assert.Contains("web.json.list", capabilities.Codes);
        Assert.Contains("web.html.detail", capabilities.Codes);
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, domains);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            gateway.GetAsync(Mixed.Page(1), CancellationToken.None, Mixed));
        Assert.AreEqual(0, handler.Calls);
        var mapped = new CrawlDomains(allowFakeIp: true);
        Assert.IsFalse(domains.CanConnect(IPAddress.Parse("198.18.0.162")));
        Assert.IsTrue(mapped.CanConnect(IPAddress.Parse("198.18.0.162")));
        foreach (var local in new[] { "::1", "127.0.0.1", "169.254.169.254", "192.168.1.1", "::ffff:10.0.0.1" })
        {
            Assert.IsFalse(domains.CanConnect(IPAddress.Parse(local)));
            Assert.IsFalse(mapped.CanConnect(IPAddress.Parse(local)));
        }
    }
}
