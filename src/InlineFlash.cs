using System.Globalization;
using System.Text;
using System.Text.Json;

namespace KSpider;

/// <summary>列表与重放共用稿件身份判据。目标地址仅用于现有网页键，绝不以条目中的地址发起网络请求。</summary>
internal sealed record InlineFlash(long Id, Uri Address, string Title, string Body, long Seconds)
{
    internal const string Glh = "glh.live";
    internal const string Ths = "ths.flash";

    private static long Number(JsonElement row, string field)
    {
        var value = row.Field(field);
        var digits = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : row.StringField(field);
        return long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 0;
    }

    /// <summary>拒绝无效条目而非跳过整页里的某一稿，避免断点静默跨过缺失记录。</summary>
    internal static InlineFlash Read(string code, JsonElement row)
    {
        var id = Number(row, "id");
        var title = row.StringField("title")?.Trim();
        var body = row.StringField(code == Glh ? "content" : "digest")?.Trim();
        if (id == 0 || string.IsNullOrEmpty(body) || body.Contains('\0') || title?.Contains('\0') == true)
        {
            throw new InvalidDataException("快讯编号或正文无效");
        }
        Uri address;
        if (code == Glh)
        {
            var info = row.Field("statistic");
            var link = FormattableString.Invariant($"https://www.gelonghui.com/live/{id}");
            if (row.StringField("route") != link ||
                info.Field("isPay").ValueKind is not (JsonValueKind.Null or JsonValueKind.False) ||
                info.Field("isTrial").ValueKind is not (JsonValueKind.Null or JsonValueKind.False))
            {
                throw new InvalidDataException("格隆汇稿件身份或公开标记不符");
            }
            address = new Uri(link);
        }
        else
        {
            var link = row.StringField("url");
            var seq = Number(row, "seq");
            const string prefix = "https://news.10jqka.com.cn/";
            if (code != Ths || seq == 0 || link is null || !link.StartsWith(prefix, StringComparison.Ordinal) ||
                link.Length <= prefix.Length + 8 || !DateOnly.TryParseExact(link.AsSpan(prefix.Length, 8), "yyyyMMdd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                link[(prefix.Length + 8)..] != FormattableString.Invariant($"/c{seq}.shtml"))
            {
                throw new InvalidDataException("同花顺稿件与站内地址不匹配");
            }
            address = new Uri(link);
        }
        // 无标题的快讯按码点截取导语，避免从补充平面字符中间截断。
        if (string.IsNullOrEmpty(title))
        {
            title = string.Concat(body.EnumerateRunes().Take(40));
        }
        return new InlineFlash(id, address, title, body, Number(row, code == Glh ? "createTimestamp" : "ctime"));
    }
}
