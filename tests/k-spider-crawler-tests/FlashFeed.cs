using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using KSpider.Crawler.Common;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>把登记的双页按从旧到新存放。测试序号从一开始，与源站不连续的编号无关。</summary>
internal sealed class FlashFeed
{
    private readonly List<JsonObject> _rows = [];
    internal readonly string Name;
    internal readonly ChannelExecution Snapshot;
    internal readonly int Size;
    internal int Total => _rows.Count;
    internal bool Cursor => Name == "glh";

    internal FlashFeed(string name)
    {
        Name = name;
        Snapshot = RuleTests.Preset(name);
        Size = Cursor ? 15 : 50;
        foreach (var page in new[] { 2, 1 })
        {
            var items = Items(JsonNode.Parse(InlineFlashTests.Page(name, page))!);
            Assert.HasCount(Size, items);
            _rows.AddRange(items.Reverse().Select(item => item!.AsObject()));
        }
    }

    private JsonArray Items(JsonNode envelope) =>
        (Cursor ? envelope["result"] : envelope["data"]!["list"])!.AsArray();

    /// <summary>只在内存派生新稿。沿用登记正文，替换身份、规范链接及发布时间，不以假数据登记实站响应。</summary>
    internal void Publish(int count, int? second = null)
    {
        for (var i = 0; i < count; i++)
        {
            var n = Total + 1;
            var row = _rows[Total % (2 * Size)].DeepClone().AsObject();
            if (Cursor)
            {
                row["id"] = 3000000 + n;
                row["route"] = FormattableString.Invariant($"https://www.gelonghui.com/live/{3000000 + n}");
                // 轮询实验允许同秒发布多条。键仍由独立稿号决定，不能从时间差反推稿件数。
                row["createTimestamp"] = 1790748294 + (second ?? n);
            }
            else
            {
                row["id"] = (6000000 + n).ToString(CultureInfo.InvariantCulture);
                row["seq"] = (700000000 + n).ToString(CultureInfo.InvariantCulture);
                row["url"] = FormattableString.Invariant($"https://news.10jqka.com.cn/20260930/c{700000000 + n}.shtml");
                row["ctime"] = (1790746750 + (second ?? n)).ToString(CultureInfo.InvariantCulture);
            }
            _rows.Add(row);
        }
    }

    // 每条预期记录由测试序号直接取出，不用采集器的解析或去重结果构建期望集合。
    internal string Key(int number) => RecordKey.Create("web", 1,
        new Uri(_rows[number - 1][Cursor ? "route" : "url"]!.GetValue<string>()), null);

    internal Dictionary<string, JsonObject> Expected(IEnumerable<int> missing) =>
        Enumerable.Range(1, Total).Except(missing).ToDictionary(Key, n => _rows[n - 1]);

    /// <summary>按首页取样时的末条严格续读，或按第二次请求时的最新排序偏移一页。</summary>
    internal byte[] Read(Uri target, int page, int initialHead)
    {
        var rule = Snapshot.Crawl!;
        if (Cursor)
        {
            var expected = page == 1 ? rule.ListUrl : rule.Page(_rows[initialHead - Size]["id"]!.GetValue<int>()).AbsoluteUri;
            Assert.StartsWith(expected + "&timestamp=", target.AbsoluteUri);
        }
        else
        {
            Assert.AreEqual(rule.Page(page), target);
        }
        var head = page == 1 ? Total : (Cursor ? initialHead : Total) - Size;
        var envelope = JsonNode.Parse(InlineFlashTests.Page(Name, page))!;
        var items = Items(envelope);
        items.Clear();
        for (var i = 0; i < Size; i++)
        {
            items.Add(_rows[head - i - 1].DeepClone());
        }
        return JsonSerializer.SerializeToUtf8Bytes(envelope);
    }
}
