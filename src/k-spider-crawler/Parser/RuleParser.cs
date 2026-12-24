using System.Text;
using System.Text.Json;
using HtmlAgilityPack;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Kernel;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Parser;

/// <summary>发现和回填必须用相同的链接规则，保证去重键与最终请求地址一致。</summary>
internal abstract class RuleParser : ICrawlerParser
{
    internal abstract IEnumerable<Listing> Read(byte[] raw, CrawlRule rule, Uri page);
    internal abstract Uri Resolve(byte[] item, CrawlRule rule);
    internal abstract void Validate(byte[] raw, string path);

    protected virtual Uri? Normalize(Uri address) => address.Fragment.Length == 0
        ? address : new Uri(address.GetLeftPart(UriPartial.Query));

    protected virtual Uri? Target(Uri page, string? value, CrawlRule rule)
    {
        if (string.IsNullOrWhiteSpace(value) || value.TrimStart().StartsWith('#') ||
            !Uri.TryCreate(page, value.Trim(), out var address) || !CrawlRule.IsPublicUrl(address) ||
            !string.Equals(address.Host, rule.DetailHost ?? page.Host, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return Normalize(address);
    }
}

/// <summary>使用有限的后代选择器匹配原文元素，保留属性、空白和原始顺序。</summary>
[CrawlerParser(Code)]
internal class HtmlRuleParser : RuleParser
{
    internal const string Code = "web.html";
    protected static readonly UTF8Encoding Utf8 = new(false, true);

    // 列表与已存条目都要按原编码读取，通用 HTML 仍只接受严格 UTF-8。
    protected virtual Encoding ListEncoding(byte[] raw) => Utf8;

    protected static HtmlNode Parse(byte[] raw) => Parse(raw, Utf8, out _);

    private static HtmlNode Parse(byte[] raw, Encoding encoding, out string source)
    {
        var document = new HtmlDocument();
        try
        {
            source = encoding.GetString(raw);
            document.LoadHtml(source);
            // 验证页即使返回 200 且匹配宽泛选择器也必须停止，不采集交互提示或尝试绕过。
            var title = document.DocumentNode.SelectSingleNode("//title")?.InnerText.Trim();
            if (title is "请输入验证码" or "手机验证" or "访问受限" or "安全验证" or "Just a moment..." ||
                document.DocumentNode.SelectSingleNode("//meta[@name='aliyun_waf_aa']|//script[contains(@src,'/cdn-cgi/challenge-platform/')]") != null)
            {
                throw SourceFailure.Restricted("来源返回验证或访问限制页面");
            }
            return document.DocumentNode;
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException("页面字符编码无效", exception);
        }
    }

    private static bool Matches(HtmlNode node, string part)
    {
        var marker = part.IndexOfAny(['.', '#']);
        var tag = marker < 0 ? part : part[..marker];
        if (tag.Length > 0 && !string.Equals(node.Name, tag, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return marker < 0 || (part[marker] == '.'
            ? node.HasClass(part[(marker + 1)..]) : node.Id == part[(marker + 1)..]);
    }

    private static IEnumerable<HtmlNode> Select(HtmlNode root, string path)
    {
        var parts = path.Split(' ');
        // 从叶子反查祖先，同一元素匹配多条祖先链时也只返回一次。
        foreach (var element in root.Descendants().Where(node => node.NodeType == HtmlNodeType.Element &&
                     Matches(node, parts[^1])))
        {
            var remaining = parts.Length - 2;
            for (var node = element.ParentNode; remaining >= 0 && node != null && node != root; node = node.ParentNode)
            {
                if (Matches(node, parts[remaining]))
                {
                    remaining--;
                }
            }
            if (remaining < 0)
            {
                yield return element;
            }
        }
    }

    private Uri? Link(HtmlNode item, CrawlRule rule, Uri page)
    {
        IEnumerable<HtmlNode> links = rule.LinkPath == "." ? [item] : Select(item, rule.LinkPath);
        return links.Select(node => Target(page,
            HtmlEntity.DeEntitize(node.GetAttributeValue(rule.LinkAttribute ?? "href", "")), rule))
            .FirstOrDefault(address => address != null);
    }

    internal override IEnumerable<Listing> Read(byte[] raw, CrawlRule rule, Uri page)
    {
        var encoding = ListEncoding(raw);
        var root = Parse(raw, encoding, out var source);
        foreach (var item in Select(root, rule.ItemPath))
        {
            if (Link(item, rule, page) is { } target)
            {
                // OuterHtml 可能重排空白和属性引号。按解析器的原始位置截取，保留来源字节。
                var original = source.Substring(item.OuterStartIndex, item.OriginalOuterLength);
                yield return new Listing(target, encoding.GetBytes(original), page);
            }
        }
    }

    internal override Uri Resolve(byte[] item, CrawlRule rule)
    {
        var element = Parse(item, ListEncoding(item), out _).ChildNodes.FirstOrDefault(node => node.NodeType == HtmlNodeType.Element);
        return (element is null ? null : Link(element, rule, rule.Page(1)))
            ?? throw new InvalidDataException("条目不含允许的详情地址");
    }

    internal override void Validate(byte[] raw, string path)
    {
        if (!Select(Parse(raw), path).Any(body => body.Descendants("#text").Any(text =>
            !text.Ancestors().Any(node => node.Name is "script" or "style" or "template" or "noscript"
                || node.Id == "files" || node.Attributes["hidden"] != null) &&
            !string.IsNullOrWhiteSpace(HtmlEntity.DeEntitize(text.InnerText)))))
        {
            throw new InvalidDataException("HTML 正文为空或未匹配");
        }
    }
}

/// <summary>JSON 点分路径逐段访问属性或数组下标，不执行表达式或改写条目。</summary>
[CrawlerParser(Code)]
internal sealed class JsonRuleParser : RuleParser
{
    internal const string Code = "web.json";

    private static JsonDocument Parse(byte[] raw)
    {
        try
        {
            return JsonDocument.Parse(raw);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("响应不是有效 JSON", ex);
        }
    }

    private static JsonElement At(JsonElement value, string path)
    {
        if (path == "$")
        {
            return value;
        }
        foreach (var key in (path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path).Split('.'))
        {
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var property))
            {
                value = property;
            }
            else if (value.ValueKind == JsonValueKind.Array && int.TryParse(key, out var index) &&
                     index >= 0 && index < value.GetArrayLength())
            {
                value = value[index];
            }
            else
            {
                return default;
            }
        }
        return value;
    }

    private Uri? Link(JsonElement item, CrawlRule rule, Uri page)
    {
        var link = At(item, rule.LinkPath);
        return link.ValueKind == JsonValueKind.String ? Target(page, link.GetString(), rule) : null;
    }

    internal override IEnumerable<Listing> Read(byte[] raw, CrawlRule rule, Uri page)
    {
        using var doc = Parse(raw);
        if (page.Host == "feed.mix.sina.com.cn" && At(doc.RootElement, "$.result.status.code") is var code &&
            (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out var status) || status != 0))
        {
            throw SourceFailure.Restricted("新浪列表业务状态异常");
        }
        var array = At(doc.RootElement, rule.ItemPath);
        if (array.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("列表路径未指向数组");
        }
        foreach (var item in array.EnumerateArray())
        {
            if (Link(item, rule, page) is { } target)
            {
                yield return new Listing(target, Encoding.UTF8.GetBytes(item.GetRawText()), page);
            }
        }
    }

    internal override Uri Resolve(byte[] item, CrawlRule rule)
    {
        using var doc = Parse(item);
        return Link(doc.RootElement, rule, rule.Page(1))
            ?? throw new InvalidDataException("条目不含允许的详情地址");
    }

    internal override void Validate(byte[] raw, string path)
    {
        using var doc = Parse(raw);
        var value = At(doc.RootElement, path);
        var missing = value.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null => true,
            JsonValueKind.String => string.IsNullOrWhiteSpace(value.GetString()),
            JsonValueKind.Array => value.GetArrayLength() == 0,
            JsonValueKind.Object => !value.EnumerateObject().Any(),
            _ => false,
        };
        if (missing)
        {
            throw new InvalidDataException("JSON 正文为空或未匹配");
        }
    }
}
