using System.Globalization;
using System.Text;
using System.Text.Json;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Kernel;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Parser;

/// <summary>所有翻页参数只属于一次请求。仅满页生成下一步，禁止把任意链接作为游标。</summary>
internal abstract class FlashParser(string code) : RuleParser
{
    internal bool UsesCursor => code == InlineFlash.Glh;

    internal Uri Page(CrawlRule rule, int number, long? cursor)
    {
        if (!UsesCursor)
        {
            return rule.Page(number);
        }
        var url = number == 1 ? rule.ListUrl :
            rule.PageUrl!.Replace("{page}", cursor!.Value.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        return new Uri(url + "&timestamp=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
    }

    internal (List<Listing> Rows, long? Next) ReadPage(byte[] raw, Uri page, long? cursor)
    {
        var root = JsonArticle.Parse(raw);
        var status = root.Field(UsesCursor ? "statusCode" : "code");
        if (status.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            throw new InvalidDataException("快讯列表缺少业务状态");
        }
        if (UsesCursor ? status.GetRawText() != "200" : root.StringField("code") != "200")
        {
            throw SourceFailure.Restricted("快讯列表业务状态异常");
        }
        var items = UsesCursor ? root.Field("result") : root.Field("data").Field("list");
        var size = UsesCursor ? 15 : 50;
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > size)
        {
            throw new InvalidDataException("快讯条目列表无效或超过页长");
        }
        var rows = new List<Listing>();
        foreach (var row in items.EnumerateArray())
        {
            var item = InlineFlash.Read(code, row);
            if (UsesCursor && cursor is not null && item.Id >= cursor)
            {
                throw new InvalidDataException("快讯游标未严格向旧稿推进");
            }
            cursor = item.Id;
            rows.Add(new Listing(item.Address, Encoding.UTF8.GetBytes(row.GetRawText()), page));
        }
        return (rows, rows.Count == size ? cursor : null);
    }

    internal override IEnumerable<Listing> Read(byte[] raw, CrawlRule rule, Uri page) => ReadPage(raw, page, null).Rows;

    internal override Uri Resolve(byte[] item, CrawlRule rule) => throw new InvalidDataException("快讯不得二次请求详情");

    internal override void Validate(byte[] raw, string path) => InlineFlash.Read(code, JsonArticle.Parse(raw));
}

[CrawlerParser(InlineFlash.Glh)]
internal sealed class GlhLiveParser() : FlashParser(InlineFlash.Glh);

[CrawlerParser(InlineFlash.Ths)]
internal sealed class ThsFlashParser() : FlashParser(InlineFlash.Ths);
