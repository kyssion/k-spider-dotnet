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
            InlineFlash.Glh or InlineFlash.Ths or JsonArticle.Wscn or JsonArticle.Eastmoney => string.Empty,
            _ => throw new InvalidOperationException("文章解析器未登记正文路径"),
        })).ToArray();

    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>只读取可见文本，缺少标题或正文时不得把整个导航页当作文章。</summary>
    internal (string Title, string Body, DateTime? PublishedAt)? Parse(byte[] raw, string? sourceUrl = null)
    {
        if (Code is InlineFlash.Glh or InlineFlash.Ths)
        {
            try
            {
                var flash = InlineFlash.Read(Code, JsonArticle.Parse(raw));
                return (flash.Title, flash.Body, PublicationTime.Unix(flash.Seconds));
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }
        // 重放不信任曾经的采集校验。用已保存的请求地址复核稿号，不能按当前渠道猜测来源。
        if (Code is JsonArticle.Wscn or JsonArticle.Eastmoney)
        {
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var address))
            {
                return null;
            }
            try
            {
                var (headline, fragment, data) = JsonArticle.Read(Code, raw, address);
                var content = Text(fragment);
                return content.Length > 0 && !content.Contains('\0') ? (headline, content, PublicationTime.Json(Code, data)) : null;
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }

        // 原文字节由严格 UTF-8 解码。XPath 直接匹配属性，无需按 id 查找或收集未闭合标签诊断。
        var document = new HtmlDocument
        {
            OptionUseIdAttribute = false,
            OptionReadEncoding = false,
            OptionCheckSyntax = false,
        };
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
        // 每经的 JSON-LD 在脚本节点中，仅取元数据后按原有规则排除脚本。
        var published = Code == "nbd.news" ? PublicationTime.Html(Code, root) : null;
        JsonArticle.RemoveHidden(root);
        if (Code != "nbd.news")
        {
            published = PublicationTime.Html(Code, root);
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
        // 新浪把二维码推广和编辑署名放在正文容器内。只按完整类名排除区块，
        // 保留报道中的同名文字以及相近类名的普通段落。版本 2 用于核对历史稿件。
        if (Code == "sina.finance" && Version >= 3 && container?.SelectNodes("""
            .//*[contains(concat(' ', normalize-space(@class), ' '), ' appendQr_wrap ')
              or contains(concat(' ', normalize-space(@class), ' '), ' article-editor ')]
            """) is { } extras)
        {
            foreach (var extra in extras)
            {
                extra.Remove();
            }
        }
        var body = Text(container);
        return title.Length > 0 && body.Length > 0 && !title.Contains('\0') && !body.Contains('\0')
            ? (title, body, published) : null;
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
                var text = node.InnerText;
                output.Append(text.Contains('&') ? HtmlEntity.DeEntitize(text) : text);
            }
            else if (node.Name is "p" or "br" or "div" or "li" or "tr" or "td" or "th")
            {
                output.AppendLine();
            }
        }
        return string.Join('\n', output.ToString().Split(['\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }
}
