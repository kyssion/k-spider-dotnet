using KSpider.Crawler.Parser;

namespace KSpider.Crawler.Adapter;

/// <summary>各角色只声明格式和最小解析器，入口、字段与分页由渠道实例决定。</summary>
[CrawlerAdapter(Code = "web.html.list", Type = AdapterType.Source, Name = "通用 HTML 列表",
    ParserCode = HtmlRuleParser.Code, ParameterHelp = "填写列表入口、条目选择器和条目内的链接元素。")]
internal sealed class HtmlList : ISourceAdapter;

/// <summary>JSON 数组内的条目按原文保存。</summary>
[CrawlerAdapter(Code = "web.json.list", Type = AdapterType.Source, Name = "通用 JSON 列表",
    ParserCode = JsonRuleParser.Code, ParameterHelp = "填写数组路径和条目内的链接字段，例如 $.result.data 和 url。")]
internal sealed class JsonList : ISourceAdapter;

/// <summary>HTML 详情只校验正文存在，不裁剪响应。</summary>
[CrawlerAdapter(Code = "web.html.detail", Type = AdapterType.Detail, Name = "通用 HTML 详情",
    ParserCode = HtmlRuleParser.Code, ParameterHelp = "填写正文选择器，例如 div.content。")]
internal sealed class HtmlDetail : IDetailAdapter;

/// <summary>JSON 详情按声明路径检查值，保留整个响应。</summary>
[CrawlerAdapter(Code = "web.json.detail", Type = AdapterType.Detail, Name = "通用 JSON 详情",
    ParserCode = JsonRuleParser.Code, ParameterHelp = "填写非空内容路径，例如 $.data.content。")]
internal sealed class JsonDetail : IDetailAdapter;
