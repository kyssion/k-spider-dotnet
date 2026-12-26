using System.Text.Json;
using System.Text.Json.Nodes;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>夹具来源见 TestData 目录索引。只修改相关字段构造异常页面。</summary>
[TestClass]
public sealed class InlineFlashTests
{
    internal static byte[] Page(string name, int page) =>
        JsonNewsTests.Fixture((name == "glh" ? "glh_live_page" : "ths_flash_page") + page);

    [TestMethod]
    [DataRow("glh", 15, 2694746L)]
    [DataRow("thsFlash", 50, 5277395L)]
    public void FullPagesUseOnlyCanonicalAddressAndStrictPair(string name, int count, long last)
    {
        var snapshot = RuleTests.Preset(name);
        var rule = snapshot.Crawl!;
        var registry = new ChannelBindings(AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly));
        var parser = (FlashParser)registry.Rules(snapshot.SourceAdapter);
        var detail = registry.Rules(snapshot.DetailAdapter);
        var first = Page(name, 1);
        var (rows, next) = parser.ReadPage(first, parser.Page(rule, 1, null), null);
        Assert.HasCount(count, rows);
        Assert.AreEqual(last, next);
        var address = parser.Page(rule, 2, next);
        if (parser.UsesCursor)
        {
            Assert.MatchesRegex(@"^\?category=all&liveId=2694746&limit=15&timestamp=\d{13}$", address.Query);
            Assert.ThrowsExactly<InvalidDataException>(() => parser.ReadPage(first, address, next));
        }
        else
        {
            Assert.AreEqual(rule.Page(2), address);
        }
        var second = Page(name, 2);
        var more = parser.ReadPage(second, address, next).Rows;
        Assert.AreEqual(2 * count, rows.Concat(more).Select(row => row.Address).Distinct().Count());
        foreach (var row in rows.Concat(more))
        {
            Assert.IsTrue((row.Page == address ? second : first).AsSpan().IndexOf(row.Raw) >= 0);
            detail.Validate(row.Raw, rule.DetailPath);
        }
        Assert.ThrowsExactly<InvalidDataException>(() => parser.Resolve(rows[0].Raw, rule));
        foreach (var invalid in new[]
        {
            snapshot with { WriteMode = "overwrite" },
            snapshot with { WriteMode = "append" },
            snapshot with { Crawl = rule with { BatchLimit = 1 } },
            snapshot with { Crawl = rule with { DiscoveryLimit = 1 } },
            snapshot with { Crawl = rule with { PageUrl = "https://example.org/{page}" } },
        })
        {
            Assert.ThrowsExactly<FormatException>(invalid.Validate);
        }

        var envelope = JsonNode.Parse(first)!;
        var items = (name == "glh" ? envelope["result"] : envelope["data"]!["list"])!.AsArray();
        items.RemoveAt(count - 1);
        var page = rule.Page(1);
        byte[] Raw() => JsonSerializer.SerializeToUtf8Bytes(envelope);
        Assert.IsNull(parser.ReadPage(Raw(), page, null).Next);
        if (name == "glh")
        {
            items[0]!["statistic"]!["isTrial"] = true;
            Assert.ThrowsExactly<InvalidDataException>(() => parser.ReadPage(Raw(), page, null));
            items[0]!["statistic"]!["isTrial"] = null;
        }
        items[0]![rule.LinkPath] = "https://example.org/fake";
        Assert.ThrowsExactly<InvalidDataException>(() => parser.ReadPage(Raw(), page, null));
        items.RemoveAt(0);
        items[0]![rule.DetailPath] = " ";
        Assert.ThrowsExactly<InvalidDataException>(() => parser.ReadPage(Raw(), page, null));
        envelope[name == "glh" ? "statusCode" : "code"] = "403";
        Assert.ThrowsExactly<HttpRequestException>(() => parser.ReadPage(Raw(), page, null));
    }
}
