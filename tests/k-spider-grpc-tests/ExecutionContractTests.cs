using System.Text.Json;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Grpc.Tests;

[TestClass]
public sealed class ExecutionContractTests
{
    private const string Source = "web.json.list";
    private const string Detail = "web.html.detail";
    private static readonly CrawlRule Rule = new("https://example.org/news/1", "$.data", "url", "div.article");

    [TestMethod]
    [DataRow("csrc.news.list", "www.csrc.gov.cn")]
    [DataRow("ths.today.list", "news.10jqka.com.cn")]
    public void DedicatedNewsListsRequireSameHostRulesAndHtml(string source, string host)
    {
        var rule = new CrawlRule($"https://{host}/", "li", "a", "div.article");
        var item = new ChannelExecution(1, source, Detail, "skip", rule);
        item.Validate();
        Assert.IsTrue(item.AllowsHosts(new HashSet<string> { host }));
        Assert.IsFalse(item.AllowsHosts(new HashSet<string> { ChannelExecution.StatsHost }));
        Assert.ThrowsExactly<FormatException>(() => (item with { Crawl = null }).Validate());
        Assert.ThrowsExactly<FormatException>(() => (item with { Crawl = rule with { DetailHost = "example.org" } }).Validate());
        Assert.ThrowsExactly<FormatException>(() => (item with { Crawl = rule with { ListUrl = "https://example.org/" } }).Validate());
        Assert.ThrowsExactly<FormatException>(() => (item with { DetailAdapter = "web.json.detail" }).Validate());
    }

    [TestMethod]
    public void OnlyRegisteredCombinationsCanUseRules()
    {
        Assert.IsNull(ChannelExecution.FromChannel("stats.zxfb.list", "stats.zxfb.detail", "skip", "{}").Crawl);
        Assert.ThrowsExactly<FormatException>(() => ChannelExecution.FromChannel(Source, Detail, "skip", "{}"));
        Assert.ThrowsExactly<FormatException>(() => ChannelExecution.FromChannel("stats.zxfb.list", Detail, "skip", "{}"));
        Assert.ThrowsExactly<JsonException>(() => ChannelExecution.FromChannel(Source, Detail, "skip",
            """{"crawl":{"script":"x"}}"""));
        Assert.ThrowsExactly<JsonException>(() => ChannelExecution.FromChannel(Source, Detail, "skip",
            """{"crawl":{},"crawl":{}}"""));
        Assert.ThrowsExactly<FormatException>(() => ChannelExecution.FromChannel(Source, Detail, "skip",
            """{"crawl":{}}"""));
    }

    [TestMethod]
    [DataRow("http://example.org/")]
    [DataRow("https://user@example.org/")]
    [DataRow("https://127.0.0.1/")]
    [DataRow("https://localhost/")]
    [DataRow("https://example.org:8443/news")]
    [DataRow("https://example.org/{page}")]
    public void RejectsInvalidEntry(string url)
    {
        var execution = new ChannelExecution(1, Source, Detail, "skip", Rule with { ListUrl = url });
        Assert.ThrowsExactly<FormatException>(execution.Validate);
    }

    [TestMethod]
    public void RejectsInvalidPathsLimitsHostsAndTemplates()
    {
        var rules = new[]
        {
            Rule with { ItemPath = "$..data" }, Rule with { DetailPath = "//div" },
            Rule with { LinkAttribute = "href" }, Rule with { MaxPages = 2 },
            Rule with { MaxPages = 21 }, Rule with { BatchLimit = 0 }, Rule with { IntervalMs = 999 },
            Rule with { TimeoutSeconds = 31 }, Rule with { DetailHost = "*.example.org" },
            Rule with { PageUrl = "https://other.example.org/{page}" },
            Rule with { PageUrl = "https://example.org/{page}/{page}" },
        };
        foreach (var rule in rules)
        {
            Assert.ThrowsExactly<FormatException>(new ChannelExecution(1, Source, Detail, "skip", rule).Validate);
        }
    }
}
