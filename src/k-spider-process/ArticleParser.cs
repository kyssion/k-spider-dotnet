using System.Text;
using HtmlAgilityPack;

namespace KSpider.Process;

/// <summary>按详情实际来源选择正文容器，避免依赖当前渠道配置或 crawler 实体。</summary>
internal sealed record ArticleParser(string Host, string Code, int Version, string BodyPath)
{
    internal static readonly ArticleParser[] All = ArticleInputs.Parsers.Select(p =>
        new ArticleParser(p.Host, p.Code, p.Version, p.Code switch
        {
            "stats.zxfb" => "//*[contains(concat(' ', normalize-space(@class), ' '), ' trs_editor_view ')]",
            "sina.finance" => "//*[@id='artibody']",
            "nbd.news" => "//*[contains(concat(' ', normalize-space(@class), ' '), ' g-articl-text ')]",
            "csrc.news" => "//div[contains(concat(' ', normalize-space(@class), ' '), ' detail-news ')]",
            "ths.today" => "//div[contains(concat(' ', normalize-space(@class), ' '), ' news-content-parsed ')]",
            _ => throw new InvalidOperationException("文章解析器未登记正文路径"),
        })).ToArray();

    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>只读取可见文本，缺少标题或正文时不得把整个导航页当作文章。</summary>
    internal (string Title, string Body)? Parse(byte[] raw)
    {
        var document = new HtmlDocument();
        try
        {
            document.LoadHtml(Utf8.GetString(raw));
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
        var root = document.DocumentNode;
        // 总会网页的 h1 属于页脚的政府网站年度报表，不能用作稿件标题。
        var title = Code == "csrc.news" ? string.Empty : Text(root.SelectSingleNode("//h1"));
        // 统计局标题由脚本渲染。只读页面自带的元数据，不执行脚本。
        if (title.Length == 0)
        {
            var meta = root.SelectSingleNode("//meta[@name='ArticleTitle']");
            title = HtmlEntity.DeEntitize(meta?.GetAttributeValue("content", "") ?? "").Trim();
        }
        var container = root.SelectSingleNode(BodyPath);
        if (Code == "csrc.news")
        {
            // 隐藏的附件清单有文件名，但不能据此判断正文非空。
            container?.SelectSingleNode(".//*[@id='files']")?.Remove();
        }
        var body = Text(container);
        return title.Length > 0 && body.Length > 0 && !title.Contains('\0') && !body.Contains('\0')
            ? (title, body) : null;
    }

    private static string Text(HtmlNode? element)
    {
        if (element is null)
        {
            return string.Empty;
        }
        // 块级换行保留段落，行内标签不割裂文字。
        var output = new StringBuilder();
        foreach (var node in element.Descendants())
        {
            if (node.NodeType == HtmlNodeType.Text &&
                !node.Ancestors().Any(a => a.Name is "script" or "style" or "noscript" or "template"))
            {
                output.Append(HtmlEntity.DeEntitize(node.InnerText));
            }
            else if (node.Name is "p" or "br" or "div" or "li" or "tr" or "td" or "th")
            {
                output.AppendLine();
            }
        }
        return string.Join('\n', output.ToString().Split(['\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }
}
