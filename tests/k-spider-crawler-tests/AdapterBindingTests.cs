using System.Reflection;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Parser;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>独立列出生产编码和实际执行类型，避免只比较注册表生成的两个视图。</summary>
[TestClass]
public sealed class AdapterBindingTests
{
    private static readonly (string Code, Type Adapter, Type Parser)[] Expected =
    [
        ("csrc.news.list", typeof(CsrcNewsList), typeof(CsrcNewsParser)),
        ("eastmoney.news.detail", typeof(EastmoneyDetail), typeof(EastmoneyNewsParser)),
        ("eastmoney.news.list", typeof(EastmoneyList), typeof(EastmoneyNewsParser)),
        ("glh.live.detail", typeof(GlhLiveDetail), typeof(GlhLiveParser)),
        ("glh.live.list", typeof(GlhLiveList), typeof(GlhLiveParser)),
        ("stats.zxfb.detail", typeof(ReleaseDetail), typeof(ReleaseParser)),
        ("stats.zxfb.list", typeof(ReleaseList), typeof(ReleaseParser)),
        ("ths.flash.detail", typeof(ThsFlashDetail), typeof(ThsFlashParser)),
        ("ths.flash.list", typeof(ThsFlashList), typeof(ThsFlashParser)),
        ("ths.today.list", typeof(ThsTodayList), typeof(ThsTodayParser)),
        ("web.html.detail", typeof(HtmlDetail), typeof(HtmlRuleParser)),
        ("web.html.list", typeof(HtmlList), typeof(HtmlRuleParser)),
        ("web.json.detail", typeof(JsonDetail), typeof(JsonRuleParser)),
        ("web.json.list", typeof(JsonList), typeof(JsonRuleParser)),
        ("wscn.article.detail", typeof(WscnDetail), typeof(WscnArticleParser)),
        ("wscn.article.list", typeof(WscnList), typeof(WscnArticleParser)),
    ];

    /// <summary>扫描次序不影响同步顺序、元数据或下行能力，解析器按次创建。</summary>
    [TestMethod]
    public void ProductionCatalogMatchesExecutionRegardlessOfDiscoveryOrder()
    {
        var types = typeof(AdapterRegistry).Assembly.GetTypes();
        var registry = AdapterRegistry.Create(types.Reverse());
        var bindings = new ChannelBindings(registry);
        var codes = Expected.Select(e => e.Code).ToArray();
        CollectionAssert.AreEqual(codes, registry.Entries.Select(e => e.Code).ToArray());
        CollectionAssert.AreEqual(codes, bindings.Codes);
        CollectionAssert.AreEqual(codes, new CrawlerRegistration(registry).CreateMessage().Register.AdapterCapabilities.Codes.ToArray());
        CollectionAssert.AreEqual(AdapterRegistry.Create(types).Entries.ToArray(), registry.Entries.ToArray());

        foreach (var (code, adapter, parser) in Expected)
        {
            var resolved = registry.Resolve(code);
            var declaration = adapter.GetCustomAttribute<CrawlerAdapterAttribute>()!;
            var description = declaration.ParameterHelp is null ? declaration.Description
                : $"{declaration.Description}\n\n参数说明\n{declaration.ParameterHelp}".Trim();
            var role = code.EndsWith(".list", StringComparison.Ordinal) ? "source" : "detail";
            var parserCode = code.StartsWith("stats.", StringComparison.Ordinal) ? "stats.zxfb.html" : code[..code.LastIndexOf('.')];
            Assert.AreEqual(new AdapterMetadata(code, role, declaration.Name, parserCode, description), resolved.Metadata);
            Assert.AreEqual(adapter, resolved.Implementation);
            Assert.AreEqual(parser, resolved.Parser);
            var first = bindings.Rules(code);
            Assert.AreEqual(parser, first.GetType());
            Assert.AreNotSame(first, bindings.Rules(code));

            // 私有旧节点的无规则快照不能借用任一生产编码，反填角色也要拒绝。
            Assert.ThrowsExactly<FormatException>(() => new ChannelExecution(1, code, "legacy.detail", "skip", null).Validate());
            Assert.ThrowsExactly<FormatException>(() => new ChannelExecution(1, "legacy.list", code, "skip", null).Validate());
        }
        Assert.ThrowsExactly<InvalidOperationException>(() => bindings.Detail("stats.zxfb.list"));
        Assert.ThrowsExactly<InvalidOperationException>(() => bindings.List("stats.zxfb.detail", "stats.zxfb.list"));
        Assert.ThrowsExactly<InvalidOperationException>(() => bindings.Detail("web.html.detail"));
    }

    [CrawlerParser("test")]
    private sealed class Parser : ICrawlerParser;

    [CrawlerAdapter(Code = "x", Name = "  示例  ", Type = AdapterType.Source, ParserCode = "test",
        Description = "   ", ParameterHelp = "  参数  ")]
    private sealed class Source(string value) : ISourceAdapter
    {
        internal string Value { get; } = value;
    }

    [CrawlerParser("bad")]
    private sealed class MissingParserInterface;

    private sealed class MissingParserCode : ICrawlerParser;

    [CrawlerAdapter(Code = "both", Name = "两种角色", Type = AdapterType.Detail, ParserCode = "test")]
    private sealed class BothRoles : ISourceAdapter, IDetailAdapter;

    [CrawlerAdapter(Code = "absent", Name = "无角色", Type = AdapterType.Source, ParserCode = "test")]
    private sealed class MissingRole;

    [CrawlerAdapter(Code = "unnamed", Name = " ", Type = AdapterType.Source, ParserCode = "test")]
    private sealed class NoName : ISourceAdapter;

    [CrawlerAdapter(Code = "late", Name = "缺失解析器", Type = AdapterType.Source, ParserCode = "absent")]
    private sealed class MissingParser : ISourceAdapter;

    /// <summary>有效前缀后再遇到坏声明也不能发布部分结果，已发布快照不受另一次发现影响。</summary>
    [TestMethod]
    public void InvalidTailNeverPublishesPartialBindings()
    {
        Type[] valid = [typeof(Source), typeof(Parser)];
        var registry = AdapterRegistry.Create(valid);
        foreach (var invalid in new[] { typeof(MissingParserInterface), typeof(MissingParserCode), typeof(BothRoles),
                     typeof(MissingRole), typeof(NoName), typeof(MissingParser), typeof(Source), typeof(Parser) })
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => AdapterRegistry.Create([.. valid, invalid]), invalid.Name);
        }
        Assert.AreEqual(new AdapterMetadata("x", "source", "示例", "test", "参数说明\n参数"), registry.Entries.Single());
        Assert.ThrowsExactly<InvalidOperationException>(() => registry.Resolve("late"));
    }
}
