using System.Buffers;
using System.Text;
using HtmlAgilityPack;

namespace KSpider.Crawler.Kernel;

/// <summary>只识别静态页面特征。接口可能在返回验证页时仍声明 JSON，不能信任声明类型。</summary>
internal static class SourceRestriction
{
    // 首先廉价筛选，普通响应无需额外构建一份 DOM。命中关键词本身不构成拦截依据。
    private static readonly SearchValues<string> Markers = SearchValues.Create(
        ["请输入验证码", "手机验证", "访问受限", "安全验证", "Just a moment...", "aliyun_waf_aa",
            "/cdn-cgi/challenge-platform/", "geetest_slider", "acw_sc__v2=", "__jsl_clearance="],
        StringComparison.OrdinalIgnoreCase);

    /// <summary>在许可释放前检查外层页面，跳过 JSON 内嵌的 HTML 字符串和无关响应。</summary>
    internal static void Inspect(ReadOnlySpan<byte> raw)
    {
        var start = raw.StartsWith(Encoding.UTF8.Preamble) ? raw[Encoding.UTF8.Preamble.Length..] : raw;
        if (start.TrimStart(" \r\n\t"u8) is not [(byte)'<', ..])
        {
            return;
        }
        var html = Encoding.UTF8.GetString(start);
        if (!html.AsSpan().ContainsAny(Markers))
        {
            return;
        }
        var document = new HtmlDocument();
        document.LoadHtml(html);
        Check(document.DocumentNode);
    }

    /// <summary>按标题、专用标记和组件组合确认，解析器独立使用或按来源编码解码时也遵守此约束。</summary>
    internal static void Check(HtmlNode root)
    {
        var title = root.SelectSingleNode("//title")?.InnerText.Trim();
        if (title is "请输入验证码" or "手机验证" or "访问受限" or "安全验证" or "Just a moment..." ||
            root.SelectSingleNode("//meta[@name='aliyun_waf_aa']|//script[contains(@src,'/cdn-cgi/challenge-platform/')]") != null ||
            (title == "验证" && root.Descendants().Any(n => n.HasClass("geetest_slider") &&
                n.Ancestors().Any(parent => parent.HasClass("geetest_panel")))) ||
            (title == "请稍候" && ContainsScript(root, "acw_sc__v2=")) ||
            (title == "Loading" && ContainsScript(root, "__jsl_clearance=")))
        {
            throw SourceFailure.Restricted("来源返回验证或访问限制页面");
        }
    }

    private static bool ContainsScript(HtmlNode root, string marker) =>
        root.Descendants("script").Any(script => script.InnerHtml.Contains(marker, StringComparison.Ordinal));
}
