using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>格隆汇离线请求预算。第三页以后的顺序只是假设，不生成请求地址、响应或真实任务。</summary>
[TestClass]
public sealed class FlashBudgetTests
{
    private const int Page = 15;
    private const int Window = 2 * Page;
    private const int Horizon = 720;
    private readonly record struct Result(int Spent, int Missing, int Unconfirmed, int ExtraNeeded, int PeakExtra);

    // 保留同一批稿件的先后顺序。两次集中发稿各拆成相距一分钟的两半，或把前一分钟的稿件合入这批。
    private static (string[] Keys, int[] Published) Corpus(string shape)
    {
        var batches = FlashCadence.Timeline.ToArray().ToDictionary(x => x.Second, x => x.Count);
        foreach (var peak in new[] { 230, 650 })
        {
            if (shape == "拆分")
            {
                Assert.AreEqual(0, batches[peak] % 2);
                batches.Add(peak - 30, batches[peak] / 2);
                batches.Add(peak + 30, batches[peak] / 2);
                batches.Remove(peak);
            }
            else if (shape == "合并")
            {
                batches[peak] += batches[peak - 60];
                batches.Remove(peak - 60);
            }
            else
            {
                Assert.AreEqual("原样", shape);
            }
        }
        var feed = new FlashFeed("glh");
        Assert.AreEqual(Window, feed.Total);
        var published = new List<int>();
        foreach (var (second, count) in batches.OrderBy(p => p.Key))
        {
            feed.Publish(count, second);
            published.AddRange(Enumerable.Repeat(second, count));
        }
        var keys = Enumerable.Range(1, feed.Total).Select(feed.Key).ToArray();
        Assert.HasCount(283, published);
        Assert.HasCount(feed.Total, keys.ToHashSet());
        return (keys, published.ToArray());
    }

    // 预留每轮两页，剩余名额按时间先后使用。只要没看见上轮首页首键，就逐页向旧稿方向读。
    private static Result Read(string[] keys, int[] arrivals, int budget)
    {
        var spare = budget - 2 * arrivals.Length;
        Assert.IsGreaterThanOrEqualTo(0, spare);
        var head = Window;
        var stored = keys.Take(Window).ToHashSet();
        int spent = 0, unconfirmed = 0, needed = 0, peak = 0;
        foreach (var count in arrivals)
        {
            var previous = keys[head - 1];
            head += count;
            var pages = 0;
            var found = false;
            do
            {
                if (pages >= 2)
                {
                    spare--;
                }
                pages++;
                spent++;
                foreach (var key in keys.AsSpan(head - pages * Page, Page))
                {
                    found |= key == previous;
                    stored.Add(key);
                }
            }
            while (pages < 2 || (!found && spare > 0));

            // 另按新稿数量独立推导第一次遇见旧键的页码。预算耗尽后即使下轮重叠，也不能撤销前次未确认。
            var extra = Math.Max(0, count / Page + 1 - 2);
            needed += extra;
            peak = Math.Max(peak, extra);
            if (!found)
            {
                unconfirmed++;
            }
        }
        Assert.AreEqual(keys.Length, head);
        Assert.AreEqual(budget - spare, spent);

        // 与逐页读取分开，按每次发布区间中无法触及的最早几条推算期望缺键，防止同数量不同稿件。
        var remaining = budget - 2 * arrivals.Length;
        var first = Window;
        var expectedUnconfirmed = 0;
        var lost = new HashSet<string>();
        foreach (var count in arrivals)
        {
            var outside = count - Window;
            while (outside >= 0 && remaining > 0)
            {
                outside -= Page;
                remaining--;
            }
            if (outside >= 0)
            {
                expectedUnconfirmed++;
                lost.UnionWith(keys.Skip(first).Take(outside));
            }
            first += count;
        }
        Assert.IsTrue(lost.SetEquals(keys.Except(stored)));
        Assert.AreEqual(expectedUnconfirmed, unconfirmed);
        Assert.AreEqual(Math.Min(budget, 2 * arrivals.Length + needed), spent);
        return new Result(spent, lost.Count, unconfirmed, needed, peak);
    }

    /// <summary>每个间隔遍历全部整秒起点。轮询次数和末次静态重扫相同，避免通过少读几轮获得额外预算。</summary>
    [TestMethod]
    [DataRow(60, 47)]
    [DataRow(120, 105)]
    [DataRow(240, 193)]
    public void FlashBudgetAcrossPhases(int interval, int originalMissing)
    {
        var rounds = Horizon / interval + 1;
        var baseline = 2 * rounds;
        foreach (var shape in new[] { "拆分", "原样", "合并" })
        {
            var (keys, published) = Corpus(shape);
            var costs = new[] { baseline, 22, 26, 30, 36 }.Where(n => n >= baseline).Distinct().Order().ToArray();
            var results = costs.ToDictionary(n => n, _ => new List<Result>());
            for (var shift = 0; shift < interval; shift++)
            {
                var arrivals = new int[rounds];
                var next = 0;
                for (var i = 0; i < rounds; i++)
                {
                    var second = i == rounds - 1 ? 780 : (i + 1) * interval - shift;
                    while (next < published.Length && published[next] <= second)
                    {
                        arrivals[i]++;
                        next++;
                    }
                }
                Assert.AreEqual(published.Length, next);
                var missing = published.Length;
                foreach (var cost in costs)
                {
                    var result = Read(keys, arrivals, cost);
                    Assert.IsLessThanOrEqualTo(missing, result.Missing);
                    if (cost == baseline && shift == 0 && shape == "原样")
                    {
                        Assert.AreEqual(originalMissing, result.Missing);
                    }
                    results[cost].Add(result);
                    missing = result.Missing;
                }
                Assert.AreEqual(0, missing);
                Assert.AreEqual(0, results[costs[^1]][^1].Unconfirmed);
            }
            foreach (var (cost, cases) in results)
            {
                Assert.HasCount(interval, cases);
                Console.WriteLine($"补读预算 形态={shape} 间隔秒={interval} 预算={cost} " +
                    $"所需追加={Range(cases.Select(x => x.ExtraNeeded))} 单轮最多追加={cases.Max(x => x.PeakExtra)} " +
                    $"仍缺={Range(cases.Select(x => x.Missing))} 收齐起点={cases.Count(x => x.Missing == 0)} " +
                    $"全部确认起点={cases.Count(x => x.Unconfirmed == 0)} 实际请求={Range(cases.Select(x => x.Spent))}");
            }
        }
    }

    private static string Range(IEnumerable<int> values)
    {
        var low = values.Min();
        var high = values.Max();
        return low == high ? low.ToString(CultureInfo.InvariantCulture) : $"{low}–{high}";
    }

    /// <summary>刚好占满一页边界时，收齐新稿仍少一个证明重叠的旧键。下一轮静态重扫不能填补旧尾部。</summary>
    [TestMethod]
    [DataRow(29, 0)]
    [DataRow(30, 1)]
    [DataRow(31, 1)]
    [DataRow(45, 2)]
    public void FlashBudgetNeedsAnOlderKey(int count, int extra)
    {
        var keys = Corpus("原样").Keys[..(Window + count)];
        var onlyNew = Math.Max(0, (count + Page - 1) / Page - 2);
        var collected = Read(keys, [count, 0], 4 + onlyNew);
        Assert.AreEqual(0, collected.Missing);
        Assert.AreEqual(extra > onlyNew ? 1 : 0, collected.Unconfirmed);
        var confirmed = Read(keys, [count, 0], 4 + extra);
        Assert.AreEqual(new Result(4 + extra, 0, 0, extra, extra), confirmed);
        var twoPages = Read(keys, [count, 0], 4);
        Assert.AreEqual(Math.Max(0, count - Window), twoPages.Missing);
    }
}
