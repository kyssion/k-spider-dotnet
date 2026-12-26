using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Common;
using KSpider.Crawler.Parser;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>离线比较可见信号与实际缺口。只在实验中保留每轮所有链接，未给运行任务增加状态。</summary>
[TestClass]
public sealed class FlashRiskTests
{
    // 刻意不包含受控的发稿数。Unique、Added 对应任务计数，Overlap 仅从实验记录的两轮键集合求得。
    private readonly record struct Signal(int Unique, int Added, int Overlap);
    private sealed record Sample(Signal Current, Signal Next, int Pending, int Lost);
    private readonly record struct Score(int TruePositive, int FalsePositive, int FalseNegative, int TrueNegative);

    /// <summary>用正式解析器发出的翻页参数取第二页，保留同次派发去重后的网页键。</summary>
    private static HashSet<string> ReadWindow(FlashFeed feed, FlashParser parser, int insert)
    {
        var rule = feed.Snapshot.Crawl!;
        var initialHead = feed.Total;
        var first = parser.Page(rule, 1, null);
        var (rows, cursor) = parser.ReadPage(feed.Read(first, 1, initialHead), first, null);
        Assert.HasCount(feed.Size, rows);
        Assert.IsNotNull(cursor);
        feed.Publish(insert);
        var second = parser.Page(rule, 2, cursor);
        var more = parser.ReadPage(feed.Read(second, 2, initialHead), second, cursor).Rows;
        Assert.HasCount(feed.Size, more);
        return rows.Concat(more).Select(row => RecordKey.Create("web", 1, row.Address, null)).ToHashSet();
    }

    private static Sample Observe(string name, FlashParser parser, int before, int between)
    {
        var feed = new FlashFeed(name);
        var previous = ReadWindow(feed, parser, 0);
        Assert.HasCount(feed.Total, previous);
        feed.Publish(before);
        var current = ReadWindow(feed, parser, between);
        // 下一轮不再发稿。当前尚缺的键若仍在静态窗口内，就不能记作窗口外漏稿。
        var next = ReadWindow(feed, parser, 0);
        var inventory = feed.Expected([]).Keys;
        var pending = inventory.Except(previous).Except(current).ToHashSet();
        var lost = pending.Except(next).ToHashSet();
        var observed = new Signal(current.Count, current.Except(previous).Count(), current.Intersect(previous).Count());
        var followup = new Signal(next.Count, next.Except(previous).Except(current).Count(), next.Intersect(current).Count());
        Assert.AreEqual(pending.Count - lost.Count, followup.Added);
        return new Sample(observed, followup, pending.Count, lost.Count);
    }

    private static Score Evaluate(IEnumerable<Sample> samples, Func<Sample, bool> warn)
    {
        int tp = 0, fp = 0, fn = 0, tn = 0;
        foreach (var sample in samples)
        {
            switch (warn(sample), sample.Lost > 0)
            {
                case (true, true): tp++; break;
                case (true, false): fp++; break;
                case (false, true): fn++; break;
                case (false, false): tn++; break;
            }
        }
        return new Score(tp, fp, fn, tn);
    }

    /// <summary>同一组边界分别用于两站，不按样本命中情况调整阈值。每个组合都从登记的原始双页重新开始。</summary>
    [TestMethod]
    [DataRow("glh")]
    [DataRow("thsFlash")]
    public void FlashRiskSignalsAgainstStableRescan(string name)
    {
        var registry = new ChannelBindings(AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly));
        var parser = (FlashParser)registry.Rules(RuleTests.Preset(name).SourceAdapter);
        var size = new FlashFeed(name).Size;
        var window = 2 * size;
        int[] before = [0, 1, size - 1, size, size + 1, window - 3, window - 2, window - 1, window, window + 1, window + 5];
        int[] between = [0, 1, 3, size - 1, size, size + 1, window, window + 3];
        var cases = (from b in before from i in between select (b, i)).ToDictionary(
            pair => pair, pair => Observe(name, parser, pair.b, pair.i));
        var samples = cases.Values;
        var cursor = parser.UsesCursor;
        Assert.HasCount(88, samples);
        var complete = samples.Count(s => s.Pending == 0);
        var late = samples.Count(s => s.Pending > 0 && s.Lost == 0);
        var missed = samples.Count(s => s.Lost > 0);
        Assert.AreEqual(cursor ? (9, 54, 25) : (9, 31, 48), (complete, late, missed));
        Console.WriteLine($"来源={name} 完整={complete} 补回={late} 仍缺={missed}");

        void Check(string rule, Func<Sample, bool> warn, Score glh, Score ths)
        {
            var score = Evaluate(samples, warn);
            Assert.AreEqual(cursor ? glh : ths, score, rule);
            Console.WriteLine($"来源={name} 信号={rule} 真阳={score.TruePositive} 误报={score.FalsePositive} " +
                $"漏报={score.FalseNegative} 真阴={score.TrueNegative}");
        }
        Check("满窗新增", s => s.Current.Added == window, new(17, 7, 8, 56), new(17, 2, 31, 38));
        Check("相邻无重叠", s => s.Current.Overlap == 0, new(17, 7, 8, 56), new(45, 7, 3, 33));
        Check("页间重复", s => s.Current.Unique < window, new(0, 0, 25, 63), new(28, 27, 20, 13));
        Check("两次相邻任一无重叠", s => s.Current.Overlap == 0 || s.Next.Overlap == 0,
            new(25, 15, 0, 48), new(45, 7, 3, 33));
        // 仅在本组初始库恰含上一窗口、静态重扫及单次完整派发的前提下，两种规则才可作此对照。
        Check("两轮任一全部为新键", s => s.Current.Added == s.Current.Unique || s.Next.Added == s.Next.Unique,
            new(25, 15, 0, 48), new(45, 7, 3, 33));

        // 按实际可见的计数和交集分组。若同一组同时出现正反例，无法据此给出唯一结论。
        var groups = samples.GroupBy(s => (s.Current, s.Next)).ToArray();
        var ambiguous = groups.Where(g => g.Any(s => s.Lost == 0) && g.Any(s => s.Lost > 0)).ToArray();
        var uncertain = ambiguous.Sum(g => g.Count());
        Assert.AreEqual(cursor ? (63, 15, 40) : (40, 10, 58), (groups.Length, ambiguous.Length, uncertain));
        Console.WriteLine($"来源={name} 观测组合={groups.Length} 混合组={ambiguous.Length} 无法区分={uncertain}");
        var exact = cases[(window, 0)];
        var overflow = cases[(window + 1, 0)];
        Assert.AreEqual((0, 1), (exact.Lost, overflow.Lost));
        Assert.AreEqual((exact.Current, exact.Next), (overflow.Current, overflow.Next));
        if (!cursor)
        {
            // 翻页间新增超过两页时，前后都有重叠，仍可能跳过中间几条。
            var hidden = cases[(0, window + 3)];
            Assert.AreEqual((size, size, 3), (hidden.Current.Overlap, hidden.Next.Overlap, hidden.Lost));
        }
    }
}
