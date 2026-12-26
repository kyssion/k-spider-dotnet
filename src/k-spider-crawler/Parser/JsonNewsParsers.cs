using System.Text;
using System.Text.Json;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Kernel;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Parser;

/// <summary>两类来源共用原始片段及规范地址算法。列表外壳与内容字段彼此独立。</summary>
internal abstract class JsonNewsParser(string code) : RuleParser
{
    internal override IEnumerable<Listing> Read(byte[] raw, CrawlRule rule, Uri page)
    {
        var root = JsonArticle.Parse(raw);
        var wscn = code == JsonArticle.Wscn;
        var status = root.Field("code");
        if (status.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            throw new InvalidDataException("文章列表缺少业务状态");
        }
        if (wscn ? status.ValueKind != JsonValueKind.Number || status.GetRawText() != "20000" :
            root.StringField("code") != "1")
        {
            throw SourceFailure.Restricted("文章列表业务状态异常");
        }
        var items = root.Field("data").Field(wscn ? "items" : "list");
        if (items.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("文章列表缺少条目数组");
        }
        foreach (var item in items.EnumerateArray())
        {
            if (!string.IsNullOrWhiteSpace(item.StringField("title")) && JsonArticle.Target(code, item, true) is { } address)
            {
                // 保留空白和转义字节，重复键由通用轮次按地址处理。
                yield return new Listing(address, Encoding.UTF8.GetBytes(item.GetRawText()), page);
            }
        }
    }

    internal override Uri Resolve(byte[] item, CrawlRule rule)
    {
        var row = JsonArticle.Parse(item);
        var target = JsonArticle.Target(code, row, true);
        if (target is null || string.IsNullOrWhiteSpace(row.StringField("title")))
        {
            throw new InvalidDataException("原始条目没有可访问的文章编号");
        }
        // 仅在实际请求时补充毫秒参数。资源键和详情键均使用发现时的稳定稿号。
        return code == JsonArticle.Eastmoney
            ? new Uri(target, FormattableString.Invariant($"?guid={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}"))
            : target;
    }

    internal override void Validate(byte[] raw, string path) =>
        throw new InvalidDataException("文章详情必须提供实际请求地址");

    internal override void ValidateAt(byte[] raw, string path, Uri address)
    {
        var (_, body, _) = JsonArticle.Read(code, raw, address);
        SourceRestriction.Check(body);
    }
}

[CrawlerParser(JsonArticle.Wscn)]
internal sealed class WscnArticleParser() : JsonNewsParser(JsonArticle.Wscn);

[CrawlerParser(JsonArticle.Eastmoney)]
internal sealed class EastmoneyNewsParser() : JsonNewsParser(JsonArticle.Eastmoney);
