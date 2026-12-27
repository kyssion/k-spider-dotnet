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
        var isFlash = Code is InlineFlash.Glh or InlineFlash.Ths;
        if (!isFlash && Code is not (JsonArticle.Wscn or JsonArticle.Eastmoney))
        {
            return ParseHtml(raw);
        }

        try
        {
            // 快讯的列表条目就是完整原文，不要求另有详情请求地址。
            if (isFlash)
            {
                var flash = InlineFlash.Read(Code, JsonArticle.Parse(raw));
                return (flash.Title, flash.Body, PublicationTime.Unix(flash.Seconds));
            }

            // 重放仍须用入库时的详情地址核对稿号，不能按当前渠道猜测来源。
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out var address))
            {
                return null;
            }
            var (headline, fragment, data) = JsonArticle.Read(Code, raw, address);
            var content = Text(fragment);
            return IsUsable(content) ? (headline, content, PublicationTime.Json(Code, data)) : null;
        }
        catch (InvalidDataException)
        {
            // 两类 JSON 的身份或载荷校验失败都按内容失败处理，其他异常交给批次调用方。
            return null;
        }
    }

    /// <summary>正文和标题必须能作为 PostgreSQL 文本写入，不能让空字符导致整批拒写。</summary>
    private static bool IsUsable(string value) => value.Length > 0 && !value.Contains('\0');

    /// <summary>正文和标题只从可见节点提取。每日经济新闻的发布时间依赖清理前的脚本元数据。</summary>
    private (string Title, string Body, DateTime? PublishedAt)? ParseHtml(byte[] raw)
    {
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
        var usesJsonLd = Code == "nbd.news";
        var published = usesJsonLd ? PublicationTime.Html(Code, root) : null;
        JsonArticle.RemoveHidden(root);
        if (!usesJsonLd)
        {
            published = PublicationTime.Html(Code, root);
        }
        var title = ReadTitle(root);
        var body = ReadBody(root);
        return IsUsable(title) && IsUsable(body) ? (title, body, published) : null;
    }

    /// <summary>证监会的 h1 属于页脚年度报表。统计局标题由脚本渲染，回退时只读页面元数据。</summary>
    private string ReadTitle(HtmlNode root)
    {
        var title = Code == "csrc.news" ? string.Empty : Text(root.SelectSingleNode("//h1"));
        if (title.Length > 0)
        {
            return title;
        }
        var meta = root.SelectSingleNode("//meta[@name='ArticleTitle']");
        return HtmlEntity.DeEntitize(meta?.GetAttributeValue("content", "") ?? "").Trim();
    }

    /// <summary>仅在登记的正文容器内清理来源特有的非正文节点，保留历史版本的重放行为。</summary>
    private string ReadBody(HtmlNode root)
    {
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
        return Text(container);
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
