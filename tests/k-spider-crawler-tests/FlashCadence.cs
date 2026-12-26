using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>所有轮询间隔共用同一条虚拟时间线。按最初登记的双页预热，此后的 283 条才计入覆盖与延迟。</summary>
internal sealed class FlashCadence(string name)
{
    internal FlashFeed Feed { get; } = new(name);
    internal readonly record struct Step(int Second, bool Failed, bool Retry, int? Resume, int Added, int[] Missing);
    internal readonly record struct Coverage(int Calls, int Missing, int WithinMinute, int Median, int P95, int Maximum, int Sum);
    private readonly Dictionary<string, int> _published = [];
    private readonly Dictionary<string, int> _firstSeen = [];

    // 发布时刻与采集节奏独立。第四分钟的故障和重派之间固定插入一批，正常轮也在完全相同的时刻发布。
    private static readonly (int Second, int Count)[] Arrivals = [
        (50, 8), (110, 20), (170, 22), (230, 48), (255, 17), (290, 16), (350, 12),
        (410, 26), (470, 6), (530, 15), (590, 27), (650, 56), (710, 10),
    ];

    // 离线预算对照复用原始发稿时刻，不能让某组改写其他组的输入。
    internal static ReadOnlySpan<(int Second, int Count)> Timeline => Arrivals;

    /// <summary>按序号计算期望入库集合，与正式解析器和仓储独立。返回时只展开当时已经发布的原文。</summary>
    internal IEnumerable<Step> Poll(int interval, bool interrupt)
    {
        Assert.IsTrue(interval is 60 or 120 or 240);
        var window = Feed.Total;
        var covered = Enumerable.Range(1, window).ToHashSet();
        var next = 0;
        void Advance(int second)
        {
            while (next < Arrivals.Length && Arrivals[next].Second <= second)
            {
                var (at, count) = Arrivals[next++];
                var first = Feed.Total + 1;
                Feed.Publish(count, at);
                for (var number = first; number <= Feed.Total; number++)
                {
                    _published.Add(Feed.Key(number), at);
                }
            }
        }

        int[] Missing() => Enumerable.Range(1, Feed.Total).Except(covered).ToArray();
        for (var second = interval; second <= 720; second += interval)
        {
            Advance(second);
            var head = Feed.Total;
            var prior = covered.Count;
            var fail = interrupt && second == 240;
            var length = fail ? Feed.Size : window;
            covered.UnionWith(Enumerable.Range(head - length + 1, length));
            yield return new Step(second, fail, false, null, covered.Count - prior, Missing());
            if (!fail)
            {
                continue;
            }

            // 格隆汇仅续读原窗口第二页，同花顺重新读取当前两页。任务新增数累计到同一任务。
            Advance(second + 30);
            var last = Feed.Cursor ? head - Feed.Size : Feed.Total;
            var take = Feed.Cursor ? Feed.Size : window;
            covered.UnionWith(Enumerable.Range(last - take + 1, take));
            yield return new Step(second + 30, false, true, Feed.Cursor ? head : null, covered.Count - prior, Missing());
        }
        // 最后增加一次两站全档相同的静态重扫，区分暂时迟到和已滑出窗口的稿件。
        yield return new Step(780, false, false, null, 0, Missing());
    }

    /// <summary>只按返回时可见的持久键计首次入库，忽略预热稿和重复读取。</summary>
    internal void Observe(string key, int second)
    {
        if (_published.ContainsKey(key))
        {
            _firstSeen.TryAdd(key, second);
        }
    }

    /// <summary>缺失单列，延迟仅对有首次入库时刻的稿件取最近秩。总秒数用于检查未改变分位的晚到。</summary>
    internal Coverage Check(int interval, bool interrupt, int calls)
    {
        var delays = _firstSeen.Select(pair => pair.Value - _published[pair.Key]).Order().ToArray();
        Assert.HasCount(283, _published);
        Assert.IsNotEmpty(delays);
        Assert.IsGreaterThanOrEqualTo(0, delays[0]);
        var actual = new Coverage(calls, _published.Count - delays.Length, delays.Count(t => t <= 60),
            delays[(delays.Length - 1) / 2], delays[(delays.Length * 95 - 1) / 100], delays[^1], delays.Sum());
        // 期望值由发布时间表独立按每次可读的最近一页或两页求并集，不能从数据库任务计数反推。
        Coverage expected = (Feed.Name, interval, interrupt) switch
        {
            ("glh", 60, false) => new(26, 47, 236, 10, 45, 45, 2850),
            ("glh", 60, true) => new(27, 47, 236, 10, 45, 45, 3300),
            ("glh", 120, false) => new(14, 105, 105, 10, 70, 105, 6230),
            ("glh", 120, true) => new(15, 105, 105, 10, 70, 105, 6680),
            ("glh", 240, false) => new(8, 193, 46, 10, 70, 70, 3540),
            ("glh", 240, true) => new(9, 193, 46, 40, 70, 70, 3990),
            ("thsFlash", 60, false) => new(26, 0, 283, 10, 45, 45, 3425),
            ("thsFlash", 60, true) => new(28, 0, 283, 10, 15, 15, 2915),
            ("thsFlash", 120, false) => new(14, 0, 123, 70, 105, 105, 13025),
            ("thsFlash", 120, true) => new(16, 0, 140, 70, 100, 100, 12095),
            ("thsFlash", 240, false) => new(8, 8, 64, 70, 225, 225, 25305),
            ("thsFlash", 240, true) => new(10, 23, 81, 70, 190, 190, 20295),
            _ => throw new ArgumentOutOfRangeException(nameof(interval)),
        };
        Assert.AreEqual(expected, actual, $"{Feed.Name} 间隔={interval} 重派={interrupt}");
        return actual;
    }
}
