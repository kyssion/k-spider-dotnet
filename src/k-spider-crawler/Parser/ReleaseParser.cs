using System.Text.RegularExpressions;
using HtmlAgilityPack;
using KSpider.Crawler.Adapter;

namespace KSpider.Crawler.Parser;

/// <summary>原始条目与规范链接只在本轮配对，资源表不重复存储解析产物。</summary>
internal sealed record Listing(Uri Address, byte[] Raw, Uri? Page = null);

internal interface IListParser : ICrawlerParser
{
    /// <summary>内置入口与声明式规则共用来源键空间。</summary>
    string KeyPrefix { get; }
    IReadOnlyList<Listing> ReadList(byte[] html);
}

internal interface IDetailParser : ICrawlerParser
{
    /// <summary>按列表解析时使用的同一份来源约束还原旧资源地址。</summary>
    Uri GetAddress(byte[] item);
    void ValidateDetail(byte[] html);
}

/// <summary>只解释站点结构和链接，保留统计数据、格式与业务时间供后续消费方使用。</summary>
[CrawlerParser(CrawlerCodes.StatsParser)]
internal sealed partial class ReleaseParser : HtmlRuleParser, IListParser, IDetailParser
{
    /// <summary>统计局两种入口都沿用历史键，切换规则后不重复入库。</summary>
    public override string KeyPrefix => CrawlerCodes.Stats;

    // 站内相对路径和完整地址最终都必须是同一栏目下的静态稿件。
    [GeneratedRegex(@"\A/sj/zxfb/[0-9]{6}/t[0-9]{8}_[0-9]+\.html\z")]
    private static partial Regex ArticlePath();

    // 显式规则也只能选择本站同栏稿件，并沿用去查询参数的历史键。
    protected override Uri? Normalize(Uri address) => Canonical(address);

    private static Uri? Canonical(Uri address) =>
        address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 &&
        address.Host == ReleaseList.Home.Host && ArticlePath().IsMatch(address.AbsolutePath)
            ? new Uri(ReleaseList.Home, address.AbsolutePath) : null;

    private static Uri? Target(HtmlNode item)
    {
        foreach (var anchor in item.Elements("a"))
        {
            var href = anchor.GetAttributeValue("href", "");
            if (Uri.TryCreate(ReleaseList.Home, href, out var target) &&
                Canonical(target) is { } article)
            {
                return article;
            }
        }
        return null;
    }

    /// <inheritdoc />
    public Uri GetAddress(byte[] item) => ResolveItem(item);

    internal static Uri ResolveItem(byte[] item) =>
        Parse(item).Elements("li").Select(Target).FirstOrDefault(url => url != null)
        ?? throw new InvalidDataException("资源不含本站发布稿地址");

    public IReadOnlyList<Listing> ReadList(byte[] html)
    {
        var rows = new List<Listing>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var items = Parse(html).Descendants("div").Where(node => node.HasClass("list-content"))
            .SelectMany(node => node.Elements("ul")).SelectMany(node => node.Elements("li"));
        foreach (var item in items)
        {
            if (Target(item) is { } address && seen.Add(address.AbsoluteUri))
            {
                // 未修改 DOM，OuterHtml 取自原文，保留同一条目里的多端展示、空白和属性。
                rows.Add(new Listing(address, Utf8.GetBytes(item.OuterHtml)));
            }
        }
        return rows.Count == 0 ? throw new InvalidDataException("列表未找到可识别的发布稿") : rows;
    }

    /// <summary>兼容旧入口，正文检查与配置预设共用相同约束。</summary>
    public void ValidateDetail(byte[] html) => Validate(html, "div.trs_editor_view");
}
