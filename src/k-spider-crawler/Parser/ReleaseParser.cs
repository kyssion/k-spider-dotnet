using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using KSpider.Crawler.Adapter;

namespace KSpider.Crawler.Parser;

/// <summary>原始条目与规范链接只在本轮配对，资源表不重复存储解析产物。</summary>
internal sealed record Listing(Uri Address, byte[] Raw);

internal interface IListParser : ICrawlerParser
{
    IReadOnlyList<Listing> ReadList(byte[] html);
}

internal interface IDetailParser : ICrawlerParser
{
    void ValidateDetail(byte[] html);
}

/// <summary>只解释站点结构和链接，保留统计数据、格式与业务时间供后续消费方使用。</summary>
[CrawlerParser(Code)]
internal sealed partial class ReleaseParser : IListParser, IDetailParser
{
    internal const string Code = "stats.zxfb.html";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // 站内相对路径和完整地址最终都必须是同一栏目下的静态稿件。
    [GeneratedRegex(@"\A/sj/zxfb/[0-9]{6}/t[0-9]{8}_[0-9]+\.html\z")]
    private static partial Regex ArticlePath();

    private static HtmlNode Parse(byte[] raw)
    {
        var document = new HtmlDocument();
        try
        {
            document.LoadHtml(Utf8.GetString(raw));
            return document.DocumentNode;
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("发布页不是有效的 UTF-8", exception);
        }
    }

    private static Uri? Target(HtmlNode item)
    {
        foreach (var anchor in item.Elements("a"))
        {
            var href = anchor.GetAttributeValue("href", "");
            if (Uri.TryCreate(ReleaseList.Home, href, out var target) &&
                target.Scheme == Uri.UriSchemeHttps && target.IsDefaultPort &&
                target.UserInfo.Length == 0 && target.Host == ReleaseList.Home.Host &&
                ArticlePath().IsMatch(target.AbsolutePath))
            {
                return new Uri(ReleaseList.Home, target.AbsolutePath);
            }
        }
        return null;
    }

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

    public void ValidateDetail(byte[] html)
    {
        var bodies = Parse(html).Descendants("div").Where(node => node.HasClass("trs_editor_view"));
        if (!bodies.Any(body => body.Descendants("#text").Any(text =>
                text.ParentNode.Name is not ("style" or "script") &&
                !string.IsNullOrWhiteSpace(HtmlEntity.DeEntitize(text.InnerText)))))
        {
            throw new InvalidDataException("发布稿缺少正文，未保存详情");
        }
    }
}
