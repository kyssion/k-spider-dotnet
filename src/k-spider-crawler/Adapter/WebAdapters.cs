namespace KSpider.Crawler.Adapter;

/// <summary>各角色只声明格式和最小解析器，入口、字段与分页由渠道实例决定。</summary>
[CrawlerAdapter(Code = CrawlerCodes.Html + ".list", Type = AdapterType.Source, Name = "通用 HTML 列表",
    ParserCode = CrawlerCodes.Html, ParameterHelp = "填写列表入口、条目选择器和条目内的链接元素。")]
internal sealed class HtmlList : ISourceAdapter;

/// <summary>要闻与其他栏目共用门户列表，必须使用专用解析器筛选链接。</summary>
[CrawlerAdapter(Code = CrawlerCodes.CsrcNews + ".list", Type = AdapterType.Source, Name = "中国证监会 · 要闻列表",
    ParserCode = CrawlerCodes.CsrcNews, ParameterHelp = "使用证监会要闻预设，搭配同站 HTML 详情。")]
internal sealed class CsrcNewsList : ISourceAdapter;

/// <summary>同花顺的列表与详情编码不同，节点明确声明该能力后才接单。</summary>
[CrawlerAdapter(Code = CrawlerCodes.ThsToday + ".list", Type = AdapterType.Source, Name = "同花顺 · 财经要闻列表",
    ParserCode = CrawlerCodes.ThsToday, ParameterHelp = "使用同花顺财经要闻预设，搭配同站 HTML 详情。")]
internal sealed class ThsTodayList : ISourceAdapter;

/// <summary>JSON 数组内的条目按原文保存。</summary>
[CrawlerAdapter(Code = CrawlerCodes.Json + ".list", Type = AdapterType.Source, Name = "通用 JSON 列表",
    ParserCode = CrawlerCodes.Json, ParameterHelp = "填写数组路径和条目内的链接字段，例如 $.result.data 和 url。")]
internal sealed class JsonList : ISourceAdapter;

/// <summary>HTML 详情只校验正文存在，不裁剪响应。</summary>
[CrawlerAdapter(Code = CrawlerCodes.Html + ".detail", Type = AdapterType.Detail, Name = "通用 HTML 详情",
    ParserCode = CrawlerCodes.Html, ParameterHelp = "填写正文选择器，例如 div.content。")]
internal sealed class HtmlDetail : IDetailAdapter;

/// <summary>JSON 详情按声明路径检查值，保留整个响应。</summary>
[CrawlerAdapter(Code = CrawlerCodes.Json + ".detail", Type = AdapterType.Detail, Name = "通用 JSON 详情",
    ParserCode = CrawlerCodes.Json, ParameterHelp = "填写非空内容路径，例如 $.data.content。")]
internal sealed class JsonDetail : IDetailAdapter;

/// <summary>两段各自声明能力，避免任一通用 JSON 节点接到未实现的身份校验。</summary>
[CrawlerAdapter(Code = JsonArticle.Wscn + ".list", Type = AdapterType.Source, Name = "华尔街见闻 · 免费文章列表",
    ParserCode = JsonArticle.Wscn, ParameterHelp = "限免费文章预设，按稿号去重。")]
internal sealed class WscnList : ISourceAdapter;

/// <summary>回填时仍核对公开状态和申请的稿号。</summary>
[CrawlerAdapter(Code = JsonArticle.Wscn + ".detail", Type = AdapterType.Detail, Name = "华尔街见闻 · 免费文章详情",
    ParserCode = JsonArticle.Wscn)]
internal sealed class WscnDetail : IDetailAdapter;

/// <summary>财经导读只从列表取稿号，详情主机独立授权。</summary>
[CrawlerAdapter(Code = JsonArticle.Eastmoney + ".list", Type = AdapterType.Source, Name = "东方财富 · 财经导读列表",
    ParserCode = JsonArticle.Eastmoney, ParameterHelp = "限财经导读栏目，节点须同时允许列表与正文接口。")]
internal sealed class EastmoneyList : ISourceAdapter;

/// <summary>详情使用独立的 JSON 接口响应判据。</summary>
[CrawlerAdapter(Code = JsonArticle.Eastmoney + ".detail", Type = AdapterType.Detail, Name = "东方财富 · 财经导读详情",
    ParserCode = JsonArticle.Eastmoney)]
internal sealed class EastmoneyDetail : IDetailAdapter;

/// <summary>格隆汇快讯列表使用同页原文，仅已实现整页写入的节点声明该能力。</summary>
[CrawlerAdapter(Code = GlhLiveList.Code, Type = AdapterType.Source, Name = "格隆汇 · 快讯列表",
    ParserCode = InlineFlash.Glh, ParameterHelp = "快讯预设仅支持跳过重复，列表已含全文，无需请求详情。")]
internal sealed class GlhLiveList : ISourceAdapter
{
    /// <summary>接单和重派只恢复此适配器写下的稿号游标。</summary>
    internal const string Code = InlineFlash.Glh + ".list";
}

/// <summary>格隆汇快讯原文使用同页原文，仅已实现整页写入的节点声明该能力。</summary>
[CrawlerAdapter(Code = InlineFlash.Glh + ".detail", Type = AdapterType.Detail, Name = "格隆汇 · 快讯原文",
    ParserCode = InlineFlash.Glh, ParameterHelp = "快讯预设仅支持跳过重复，列表已含全文，无需请求详情。")]
internal sealed class GlhLiveDetail : IDetailAdapter;

/// <summary>同花顺快讯列表使用同页原文，仅已实现整页写入的节点声明该能力。</summary>
[CrawlerAdapter(Code = InlineFlash.Ths + ".list", Type = AdapterType.Source, Name = "同花顺 · 快讯列表",
    ParserCode = InlineFlash.Ths, ParameterHelp = "快讯预设仅支持跳过重复，列表已含全文，无需请求详情。")]
internal sealed class ThsFlashList : ISourceAdapter;

/// <summary>同花顺快讯原文使用同页原文，仅已实现整页写入的节点声明该能力。</summary>
[CrawlerAdapter(Code = InlineFlash.Ths + ".detail", Type = AdapterType.Detail, Name = "同花顺 · 快讯原文",
    ParserCode = InlineFlash.Ths, ParameterHelp = "快讯预设仅支持跳过重复，列表已含全文，无需请求详情。")]
internal sealed class ThsFlashDetail : IDetailAdapter;
