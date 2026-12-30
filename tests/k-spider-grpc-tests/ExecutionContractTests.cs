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

    /// <summary>通用列表和详情独立选格式，不能因新增专用配对而要求两端同构。</summary>
    [TestMethod]
    [DataRow("web.html.list", "web.html.detail")]
    [DataRow("web.html.list", "web.json.detail")]
    [DataRow("web.json.list", "web.html.detail")]
    [DataRow("web.json.list", "web.json.detail")]
    public void GenericFormatsRemainIndependent(string list, string detail)
    {
        var rule = Rule with
        {
            ItemPath = list == Source ? "$.data" : "ul li",
            DetailPath = detail == Detail ? "div.article" : "$.article",
        };
        var execution = new ChannelExecution(1, list, detail, "overwrite", rule);
        execution.Validate();
        Assert.ThrowsExactly<FormatException>((execution with { Crawl = null }).Validate);
    }

    /// <summary>历史私有编码仍由节点目录核对，两端都没有专用角色才能使用无规则兼容路径。</summary>
    [TestMethod]
    public void LegacyPairCannotCarryRulesOrClaimReservedRoles()
    {
        var legacy = ChannelExecution.FromChannel("legacy.list", "legacy.detail", "skip", "{}");
        Assert.IsTrue(legacy.AllowsHosts(null));
        Assert.ThrowsExactly<FormatException>((legacy with { Crawl = Rule }).Validate);
        Assert.ThrowsExactly<FormatException>((legacy with { DetailAdapter = "ths.today.list" }).Validate);
        Assert.ThrowsExactly<FormatException>((legacy with { SourceAdapter = "stats.zxfb.list" }).Validate);
        Assert.ThrowsExactly<FormatException>((legacy with { DetailAdapter = "web.unknown.detail" }).Validate);
    }

    /// <summary>统计局旧任务可省略规则，但保留编码仍须按原角色成对出现。</summary>
    [TestMethod]
    [DataRow("stats.zxfb.detail", "stats.zxfb.list")]
    [DataRow("stats.zxfb.detail", "legacy.detail")]
    [DataRow("legacy.list", "stats.zxfb.list")]
    public void SwappedStatsRolesCannotFallBackToLegacy(string source, string detail)
    {
        Assert.ThrowsExactly<FormatException>(() => ChannelExecution.FromChannel(source, detail, "skip", "{}"));
        var restored = new ChannelExecution(1, source, detail, "skip", null);
        Assert.ThrowsExactly<FormatException>(restored.Validate);
    }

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

    /// <summary>旧快照不添加新限制，追新预算可以独立于详情名额，不能扩大其他模式。</summary>
    [TestMethod]
    public void DiscoveryLimitIsOptionalAndRestrictedToSkip()
    {
        var legacy = new ChannelExecution(1, Source, Detail, "skip", Rule with { BatchLimit = 1 });
        var json = JsonSerializer.Serialize(legacy, ChannelExecution.Json);
        Assert.IsFalse(json.Contains("discovery_limit", StringComparison.Ordinal));
        foreach (var limit in new[] { 1, 10000 })
        {
            var crawl = Rule with { BatchLimit = 20, DiscoveryLimit = limit };
            var extra = JsonSerializer.Serialize(new { crawl }, ChannelExecution.Json);
            var frozen = ChannelExecution.FromChannel(Source, Detail, "skip", extra);
            Assert.AreEqual(crawl, frozen.Crawl);
            foreach (var mode in new[] { "append", "overwrite" })
            {
                Assert.ThrowsExactly<FormatException>(() => ChannelExecution.FromChannel(Source, Detail, mode, extra));
            }
        }
    }

    [TestMethod]
    public void RejectsInvalidPathsLimitsHostsAndTemplates()
    {
        var rules = new[]
        {
            Rule with { ItemPath = "$..data" }, Rule with { DetailPath = "//div" },
            Rule with { LinkAttribute = "href" }, Rule with { MaxPages = 2 },
            Rule with { DiscoveryLimit = 0 }, Rule with { DiscoveryLimit = 10001 },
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
