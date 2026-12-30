using System.Text.Json;
using KSpider.Crawler.Adapter;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>从已有渠道预设核对任务快照和节点目录的配对约束，解析内容由各来源夹具独立验证。</summary>
[TestClass]
public sealed class SourceBindingTests
{
    /// <summary>从表单预设往返持久快照，再核对节点实际注册的两端解析器。编码错位不能降级为旧任务。</summary>
    [TestMethod]
    [DataRow("sina", "web.json", "web.html")]
    [DataRow("nbd", "web.html", "web.html")]
    [DataRow("csrc", "csrc.news", "web.html")]
    [DataRow("ths", "ths.today", "web.html")]
    [DataRow("wscn", "wscn.article", "wscn.article")]
    [DataRow("eastmoney", "eastmoney.news", "eastmoney.news")]
    [DataRow("glh", "glh.live", "glh.live")]
    [DataRow("thsFlash", "ths.flash", "ths.flash")]
    public void PresetBindsBothRolesAfterRestore(string name, string list, string detail)
    {
        var preset = RuleTests.Preset(name);
        var json = JsonSerializer.Serialize(preset, ChannelExecution.Json);
        var restored = JsonSerializer.Deserialize<ChannelExecution>(json, ChannelExecution.Json)!;
        restored.Validate();
        Assert.AreEqual(preset, restored);
        Assert.AreEqual(1, restored.Version);
        Assert.AreEqual(list + ".list", restored.SourceAdapter);
        Assert.AreEqual(detail + ".detail", restored.DetailAdapter);
        var registry = AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly);
        Assert.AreEqual(list, registry.Resolve(restored.SourceAdapter).Metadata.ParserCode);
        Assert.AreEqual(detail, registry.Resolve(restored.DetailAdapter).Metadata.ParserCode);

        foreach (var invalid in new[]
        {
            restored with { SourceAdapter = restored.DetailAdapter, DetailAdapter = restored.SourceAdapter },
            restored with { DetailAdapter = "stats.zxfb.detail" },
            restored with { SourceAdapter = "legacy.list", Crawl = null },
            restored with { DetailAdapter = "legacy.detail", Crawl = null },
        })
        {
            Assert.ThrowsExactly<FormatException>(invalid.Validate);
        }
    }

    /// <summary>专用 JSON 固定入口和字段，仍允许在合法范围内调整超时、间隔与文章批量。</summary>
    [TestMethod]
    [DataRow("glh", "thsFlash")]
    [DataRow("thsFlash", "glh")]
    [DataRow("wscn", "eastmoney")]
    [DataRow("eastmoney", "wscn")]
    public void DedicatedRulesRejectMixedPairsAndChangedPayloads(string name, string other)
    {
        var preset = RuleTests.Preset(name);
        var rule = preset.Crawl! with { TimeoutSeconds = 5, IntervalMs = 1500 };
        (preset with { Crawl = rule }).Validate();
        if (name is "wscn" or "eastmoney")
        {
            (preset with { WriteMode = "append", Crawl = rule with { BatchLimit = 10 } }).Validate();
        }
        var sibling = RuleTests.Preset(other);
        foreach (var invalid in new[]
        {
            preset with { DetailAdapter = sibling.DetailAdapter },
            preset with { Crawl = sibling.Crawl },
            preset with { Crawl = rule with { DetailPath = "other" } },
            preset with { Crawl = rule with { ListUrl = rule.ListUrl + "&other=1" } },
            preset with { Crawl = rule with { TimeoutSeconds = 31 } },
            preset with { SourceAdapter = preset.DetailAdapter, DetailAdapter = "legacy.detail", Crawl = null },
            preset with { SourceAdapter = "legacy.list", DetailAdapter = preset.SourceAdapter, Crawl = null },
        })
        {
            Assert.ThrowsExactly<FormatException>(invalid.Validate);
        }
    }
}
