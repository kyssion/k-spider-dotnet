using System.Text.Json;
using HtmlAgilityPack;

namespace KSpider;

/// <summary>两端共用免费稿、编号与可见正文判据。采集侧只验证响应，原始载荷仍按字节写入。</summary>
internal static class JsonArticle
{
    internal const string Wscn = "wscn.article";
    internal const string Eastmoney = "eastmoney.news";

    /// <summary>拒绝重复字段和格式错误，避免采集与重放读取不同身份。</summary>
    internal static JsonElement Parse(byte[] raw)
    {
        try
        {
            return JsonElement.Parse(raw, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("文章 JSON 无效", ex);
        }
    }

    internal static JsonElement Field(this JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value : default;

    internal static string? StringField(this JsonElement item, string key)
    {
        var field = item.Field(key);
        try
        {
            return field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException("文章文本编码无效", ex);
        }
    }

    /// <summary>只从受限数字编号构造地址，拒绝付费、试读、跨站跳转和缺失明确许可标记的见闻条目。</summary>
    internal static Uri? Target(string code, JsonElement item, bool listing)
    {
        if (code == Wscn)
        {
            var id = item.Field("id");
            if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number) || number <= 0 ||
                item.StringField("layout") != "wscn-layout" ||
                item.Field("is_priced").ValueKind != JsonValueKind.False ||
                item.Field("is_trial").ValueKind != JsonValueKind.False ||
                item.Field("is_paid").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False) ||
                item.Field("is_in_vip_privilege").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.False))
            {
                return null;
            }
            var key = id.GetRawText();
            if (listing && (item.Field("external").ValueKind != JsonValueKind.False ||
                item.StringField("uri") != "https://wallstreetcn.com/articles/" + key))
            {
                return null;
            }
            return new Uri($"https://api-one-wscn.awtmt.com/apiv1/content/articles/{key}?extract=0");
        }
        var article = item.StringField(listing ? "code" : "Art_Code");
        return code == Eastmoney && article is { Length: 18 } && article.All(char.IsAsciiDigit)
            ? new Uri("https://newsinfo.eastmoney.com/kuaixun/v2/api/article/" + article) : null;
    }

    /// <summary>只接受请求对应的整篇稿件。东方财富的请求时间不参与稿号及去重键。</summary>
    internal static (string Title, HtmlNode Body, JsonElement Data) Read(string code, byte[] raw, Uri address)
    {
        var root = Parse(raw);
        var data = root.Field("data");
        var target = Target(code, data, false);
        var wscn = code == Wscn;
        var ok = wscn ? root.Field("code").ValueKind == JsonValueKind.Number && root.Field("code").GetRawText() == "20000" :
            root.Field("success").ValueKind == JsonValueKind.Number && root.Field("success").GetRawText() == "1" &&
            root.Field("errorcode").ValueKind == JsonValueKind.Number && root.Field("errorcode").GetRawText() == "0";
        if (!ok || target is null || !address.IsAbsoluteUri || address.Fragment.Length != 0 ||
            (wscn ? address.AbsoluteUri != target.AbsoluteUri :
                address.GetLeftPart(UriPartial.Path) != target.AbsoluteUri ||
                address.Query.Length != 0 && (!address.Query.StartsWith("?guid=", StringComparison.Ordinal) ||
                    address.Query.Length != 19 || !address.Query[6..].All(char.IsAsciiDigit))))
        {
            throw new InvalidDataException("文章响应状态、免费标记或稿件身份无效");
        }
        var title = data.StringField(wscn ? "title" : "Art_Title")?.Trim();
        var body = data.StringField(wscn ? "content" : "Art_Content");
        if (string.IsNullOrWhiteSpace(title) || title.Contains('\0') || string.IsNullOrWhiteSpace(body) || body.Contains('\0'))
        {
            throw new InvalidDataException("文章缺少标题或正文");
        }
        var doc = new HtmlDocument { OptionUseIdAttribute = false, OptionReadEncoding = false, OptionCheckSyntax = false };
        doc.LoadHtml(body);
        RemoveHidden(doc.DocumentNode);
        if (!doc.DocumentNode.Descendants().Any(n => n.NodeType == HtmlNodeType.Text &&
            !string.IsNullOrWhiteSpace(HtmlEntity.DeEntitize(n.InnerText))))
        {
            throw new InvalidDataException("文章正文没有可见文字");
        }
        return (title, doc.DocumentNode, data);
    }

    /// <summary>沿子节点和兄弟节点遍历，移除隐藏祖先后直接跳过整棵子树。</summary>
    internal static void RemoveHidden(HtmlNode root)
    {
        // 字典只属于本次调用，不能把其他原文的样式或节点保留到下一篇。
        Dictionary<string, bool>? styles = null;
        var node = root.FirstChild;
        while (node is not null)
        {
            var hidden = IsHidden(node, ref styles);
            if (!hidden && node.FirstChild is { } child)
            {
                node = child;
                continue;
            }
            // 移除会断开父子和兄弟关系，先记住下一个仍在文档中的节点。
            var next = node;
            while (next != root && next.NextSibling is null)
            {
                next = next.ParentNode;
            }
            next = next.NextSibling;
            if (hidden)
            {
                node.Remove();
            }
            node = next;
        }
    }

    /// <summary>只识别静态显式隐藏。按属性名和值精确比较，避免误删含 none 的普通样式。</summary>
    private static bool IsHidden(HtmlNode node, ref Dictionary<string, bool>? styles)
    {
        if (node.NodeType != HtmlNodeType.Element)
        {
            return false;
        }
        if (node.Name is "script" or "style" or "noscript" or "template")
        {
            return true;
        }
        if (!node.HasAttributes)
        {
            return false;
        }
        if (node.Attributes.Contains("hidden"))
        {
            return true;
        }
        var style = node.GetAttributeValue("style", "");
        if (style.Length == 0)
        {
            return false;
        }
        styles ??= new Dictionary<string, bool>(StringComparer.Ordinal);
        if (styles.TryGetValue(style, out var hidden))
        {
            return hidden;
        }
        hidden = HidesText(style);
        // 超过上限仍完整解析样式，只停止收录新值，避免为每个节点都保存一份不同声明。
        if (styles.Count < 256)
        {
            styles.Add(style, hidden);
        }
        return hidden;
    }

    /// <summary>先处理编码的属性名和值。没有实体起始符的常见样式可直接按原串切片。</summary>
    private static bool HidesText(string style)
    {
        // 同一属性后声明覆盖前声明，重要声明只由后续同等优先级的声明覆盖。
        var display = (Hidden: false, Important: false);
        var visibility = (Hidden: false, Important: false);
        var declarations = style.Contains('&') ? HtmlEntity.DeEntitize(style).AsSpan() : style.AsSpan();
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
}
