using KSpider.Crawler.Parser;

namespace KSpider.Crawler.Adapter;

/// <summary>引擎只使用适配器提供的固定入口，渠道参数不能直接指定请求地址。</summary>
internal interface IListEndpoint : ISourceAdapter
{
    Uri Address { get; }
    string KeyPrefix { get; }
    string DetailCode { get; }
}

/// <summary>回填时从资源快照恢复目标，保证旧记录也走同一来源约束。</summary>
internal interface IDetailEndpoint : IDetailAdapter
{
    Uri GetAddress(byte[] item);
}

/// <summary>只轮询最新发布首页，不推算翻页地址或历史路径。</summary>
[CrawlerAdapter(Code = "stats.zxfb.list", Type = AdapterType.Source, Name = "国家统计局 · 最新发布列表",
    ParserCode = ReleaseParser.Code, Description = "采集国家统计局最新发布首页的稿件链接。",
    ParameterHelp = "搭配 stats.zxfb.detail，扩展参数填 {}，建议每小时采集一次，写入模式选 skip。")]
internal sealed class ReleaseList : IListEndpoint
{
    internal static readonly Uri Home = new("https://www.stats.gov.cn/sj/zxfb/");

    public Uri Address => Home;
    public string KeyPrefix => "stats.zxfb";
    public string DetailCode => ReleaseDetail.Code;
}

/// <summary>发布稿与源条目一一对应，详情响应整体交由原始数据阅读器展示。</summary>
[CrawlerAdapter(Code = Code, Type = AdapterType.Detail, Name = "国家统计局 · 发布稿详情",
    ParserCode = ReleaseParser.Code, ParameterHelp = "配合 stats.zxfb.list，无需额外参数。")]
internal sealed class ReleaseDetail : IDetailEndpoint
{
    internal const string Code = "stats.zxfb.detail";

    public Uri GetAddress(byte[] item) => ReleaseParser.ResolveItem(item);
}
