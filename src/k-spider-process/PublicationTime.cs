using System.Globalization;
using System.Text.Json;
using HtmlAgilityPack;

namespace KSpider.Process;

/// <summary>只读取来源明确给出的时间。附加元数据缺失不能让一篇可读稿件变成内容失败。</summary>
internal static class PublicationTime
{
    internal static DateTime? Unix(long seconds) =>
        seconds is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime : null;

    private static DateTime? Local(string? value, string format)
    {
        if (!DateTime.TryParseExact(value?.Trim(), format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            || time.Year <= 1)
        {
            return null;
        }
        return new DateTimeOffset(time, TimeSpan.FromHours(8)).UtcDateTime;
    }

    internal static DateTime? Json(string code, JsonElement data)
    {
        if (code == JsonArticle.Eastmoney)
        {
            return Local(data.StringField("Art_ShowTime"), "yyyy/MM/dd HH:mm:ss");
        }
        var seconds = data.Field("display_time");
        return seconds.ValueKind == JsonValueKind.Number && seconds.TryGetInt64(out var number) ? Unix(number) : null;
    }

    internal static DateTime? Html(string code, HtmlNode root)
    {
        string? Meta(string xpath) => root.SelectSingleNode(xpath)?.GetAttributeValue("content", "");
        switch (code)
        {
            case "stats.zxfb":
                return Local(Meta("//meta[@name='PubDate']"), "yyyy/MM/dd HH:mm");
            case "csrc.news":
                return Local(Meta("//meta[@name='PubDate']"), "yyyy-MM-dd HH:mm:ss");
            case "ths.today":
                return Local(root.SelectSingleNode("//h1/following-sibling::div[1]/div[1]/span[1]")?.InnerText, "yyyy-MM-dd HH:mm:ss");
            case "sina.finance":
                return DateTimeOffset.TryParseExact(Meta("//meta[@property='article:published_time']"),
                    "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var offset)
                    ? offset.UtcDateTime : null;
            case "nbd.news":
                // 页面另有 HTTP 旧稿元数据。只采用与规范链接完全相符的块，不执行站点脚本。
                var canonical = root.SelectSingleNode("//link[@rel='canonical']")?.GetAttributeValue("href", "");
                if (canonical?.StartsWith("https://www.nbd.com.cn/", StringComparison.Ordinal) != true)
                {
                    return null;
                }
                foreach (var script in root.SelectNodes("//script[@type='application/ld+json']") ?? Enumerable.Empty<HtmlNode>())
                {
                    try
                    {
                        var metadata = JsonElement.Parse(script.InnerText);
                        if (metadata.StringField("@id") == canonical)
                        {
                            return Local(metadata.StringField("pubDate"), "yyyy-MM-dd'T'HH:mm:ss");
                        }
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidDataException)
                    {
                        // 无效的附加元数据不参与时间选择。
                    }
                }
                return null;
            default:
                return null;
        }
    }
}
