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
        // 在选择标题和容器之前剪去隐藏子树，避免不可见的同名节点遮挡后面的真实内容。
        foreach (var hidden in root.Descendants().Where(IsHidden).ToArray())
        {
            hidden.Remove();
        }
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

    /// <summary>只识别静态显式隐藏。按属性名和值精确比较，避免误删含 none 的普通样式。</summary>
    private static bool IsHidden(HtmlNode node)
    {
        if (node.NodeType != HtmlNodeType.Element)
        {
            return false;
        }
        if (node.Attributes.Contains("hidden") || node.Name is "script" or "style" or "noscript" or "template")
        {
            return true;
        }
        var style = node.GetAttributeValue("style", "");
        if (style.Length == 0)
        {
            return false;
        }
        // 同一属性后声明覆盖前声明，重要声明只由后续同等优先级的声明覆盖。
        var display = (Hidden: false, Important: false);
        var visibility = (Hidden: false, Important: false);
        var declarations = HtmlEntity.DeEntitize(style).AsSpan();
        foreach (var part in declarations.Split(';'))
        {
            var pair = declarations[part];
            var colon = pair.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }
            var key = pair[..colon].Trim();
            var value = pair[(colon + 1)..].Trim();
            var mark = value.LastIndexOf('!');
            var important = mark >= 0 && value[(mark + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase);
            if (important)
            {
                value = value[..mark].TrimEnd();
            }
            if (key.Equals("display", StringComparison.OrdinalIgnoreCase) && (important || !display.Important))
            {
                display = (value.Equals("none", StringComparison.OrdinalIgnoreCase), important);
            }
            if (key.Equals("visibility", StringComparison.OrdinalIgnoreCase) && (important || !visibility.Important))
            {
                visibility = (value.Equals("hidden", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("collapse", StringComparison.OrdinalIgnoreCase), important);
            }
        }
        return display.Hidden || visibility.Hidden;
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
            if (node.NodeType == HtmlNodeType.Text)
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
