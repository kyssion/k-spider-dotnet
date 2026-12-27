using System.Text.Json.Nodes;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Parser;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>复用新浪滚动两页登记响应，区分解析条目数、去重结果与整批上限。</summary>
[TestClass]
public sealed class DiscoveryWindowTests
{
    [TestMethod]
    public void RepeatedPageKeepsScanningAndDoesNotRepeatWrites()
    {
        var rule = RuleTests.Mixed;
        var window = new DiscoveryWindow(new JsonRuleParser(), rule, batchLimit: null);
        var first = RuleTests.Sina("roll_page1.json");
        window.ReadPage(first, rule.Page(1), CancellationToken.None);
        Assert.HasCount(50, window.Rows);

        // 第二页原样重现第一页，已见过的链接不再交给仓储，但与真正的空页不同。
        window.ReadPage(first, rule.Page(2), CancellationToken.None);
        Assert.AreEqual(50, window.Discovered);
        Assert.IsEmpty(window.Rows);
        Assert.IsFalse(window.ShouldStop);
        Assert.IsFalse(window.Capped);
    }

    [TestMethod]
    public void WholeBatchStopsAtFirstDistinctLinkOfSecondPage()
    {
        var rule = RuleTests.Mixed;
        var window = new DiscoveryWindow(new JsonRuleParser(), rule, batchLimit: 51);
        window.ReadPage(RuleTests.Sina("roll_page1.json"), rule.Page(1), CancellationToken.None);
        Assert.IsFalse(window.ShouldStop);
        window.ReadPage(RuleTests.Sina("roll_page2.json"), rule.Page(2), CancellationToken.None);

        Assert.AreEqual(51, window.Discovered);
        Assert.HasCount(51, window.Rows);
        Assert.AreEqual(rule.Page(1), window.Rows[0].Page);
        Assert.AreEqual(rule.Page(2), window.Rows[^1].Page);
        Assert.IsTrue(window.ShouldStop);
        Assert.IsFalse(window.Capped);
    }

    [TestMethod]
    public void EmptyFirstPageFailsButEmptyContinuationEndsNormally()
    {
        var rule = RuleTests.Mixed;
        var first = RuleTests.Sina("roll_page1.json");
        var response = JsonNode.Parse(first)!;
        response["result"]!["data"]!.AsArray().Clear();
        var empty = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(response);
        var initial = new DiscoveryWindow(new JsonRuleParser(), rule, batchLimit: null);
        Assert.ThrowsExactly<InvalidDataException>(() => initial.ReadPage(empty, rule.Page(1), CancellationToken.None));

        var next = new DiscoveryWindow(new JsonRuleParser(), rule, batchLimit: null);
        next.ReadPage(first, rule.Page(1), CancellationToken.None);
        next.ReadPage(empty, rule.Page(2), CancellationToken.None);
        Assert.AreEqual(0, next.Discovered);
        Assert.IsEmpty(next.Rows);
        Assert.IsTrue(next.ShouldStop);
    }
}
