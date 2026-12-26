using System.Diagnostics;
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KSpider.Crawler.Tests.SearchAdmission;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    private readonly record struct AdmissionPlan(string Name, int Shared, bool ReserveShort);

    /// <summary>同一批不同词以两种节奏到达。放在持续加工期间，保证短查询只命中原存量。</summary>
    private async Task MeasureAdmissionAsync(HttpClient http, int rows)
    {
        var small = rows == 600;
        var count = small ? 6 : 60;
        const string absent = "未收录长检索词";
        // 三个单日查询各不相同，不触发同条件合并。六篇母本的命中篇数分别为五、五、一。
        (string Word, int Hits)[] probes = [("市场", 5), ("中", 5), ("美光", 1)];
        foreach (var (word, hits) in probes)
        {
            await CheckSearchAsync(http, word, 1, rows / 600 * hits, _ct);
        }
        await CheckSearchAsync(http, absent + "0", 0, 0, _ct);

        // 预留组总名额与较小的共享组相同。直接组名额覆盖整个序列，作为无排队的同机对照。
        AdmissionPlan[] plans = [
            new("直接", count + probes.Length, false), new("共享", small ? 3 : 24, false),
            new("共享", small ? 2 : 12, false), new("预留", small ? 1 : 11, true),
        ];

        async Task MeasureAsync(AdmissionPlan plan, int spacing)
        {
            using var shared = new SemaphoreSlim(plan.Shared, plan.Shared);
            using var reserved = new SemaphoreSlim(1, 1);
            var before = await SearchProgressAsync(rows);
            var wall = DateTimeOffset.UtcNow;
            var watch = Stopwatch.StartNew();
            var wide = new List<Task<Observation>>();
            var narrow = new List<Task<Observation>>();
            async Task SubmitAsync()
            {
                for (var i = 0; i < count; i++)
                {
                    // 按起始时刻安排每次到达，不等待上一次完成。定时唤醒过早时等到计划时刻。
                    var arrival = TimeSpan.FromMilliseconds(i * spacing);
                    while (watch.Elapsed < arrival)
                    {
                        await Task.Delay(Math.Max(1, (int)Math.Ceiling((arrival - watch.Elapsed).TotalMilliseconds)), _ct);
                    }
                    var term = absent + i.ToString(CultureInfo.InvariantCulture);
                    wide.Add(ReadAsync(shared, watch, arrival, http.Timeout,
                        token => CheckSearchAsync(http, term, 0, 0, token), _ct));
                    if ((i + 1) % (count / probes.Length) == 0)
                    {
                        var (word, hits) = probes[narrow.Count];
                        narrow.Add(ReadAsync(plan.ReserveShort ? reserved : shared, watch, arrival, http.Timeout,
                            token => CheckSearchAsync(http, word, 1, rows / 600 * hits, token), _ct));
                    }
                }
                await Task.WhenAll(wide.Concat(narrow));
            }

            var running = SubmitAsync();
            int peak;
            try
            {
                peak = await SampleSearchPeakAsync(running);
            }
            finally
            {
                await running;
            }
            Assert.IsLessThan(1000d, Math.Abs((DateTimeOffset.UtcNow - wall - watch.Elapsed).TotalMilliseconds), "排队档时钟偏移");
            var added = await SearchProgressAsync(rows) - before;
            if (rows == 300000)
            {
                Assert.IsGreaterThan(0L, added, "本档内没有加工提交");
            }
            Assert.AreEqual(plan.Shared, shared.CurrentCount);
            Assert.AreEqual(1, reserved.CurrentCount);
            var drain = await WaitForSearchAsync(false);
            var retry = await CheckSearchAsync(http, absent + "0", 0, 0, _ct);
            Console.WriteLine($"排队档 形式={plan.Name} 名额={plan.Shared + (plan.ReserveShort ? 1 : 0)} 间隔毫秒={spacing} " +
                $"活动峰值={peak} 期间加工={added} 排空毫秒={drain} 重试毫秒={retry}");
            ReportAdmission("长", await Task.WhenAll(wide), count, small);
            ReportAdmission("短", await Task.WhenAll(narrow), probes.Length, small);
        }

        // 持续到达按相反档序，降低固定先后顺序对比较的影响。
        foreach (var plan in plans)
        {
            await MeasureAsync(plan, 0);
        }
        foreach (var plan in plans.Reverse())
        {
            await MeasureAsync(plan, small ? 20 : 200);
        }
    }

    // 分位数保留所有计划请求。超时只知道期限下界，排队等待从计划到达到发出或过期。
    private static void ReportAdmission(string kind, Observation[] all, int expected, bool small)
    {
        Assert.HasCount(expected, all);
        var successful = all.Where(x => x.Result == Outcome.Success).Select(x => x.TotalMs).Order().ToArray();
        var expired = all.Count(x => x.Result == Outcome.BeforeSend);
        var canceled = all.Count(x => x.Result == Outcome.CanceledInFlight);
        var late = all.Count(x => x.Result == Outcome.LateResponse);
        Assert.AreEqual(expected, successful.Length + expired + canceled + late);
        if (small)
        {
            Assert.AreEqual(expected, successful.Length);
        }
        var index = (int)Math.Ceiling(all.Length * 0.95) - 1;
        var wait = all.Select(x => x.WaitMs).Order().ElementAt(index);
        var total = index < successful.Length ? successful[index].ToString(CultureInfo.InvariantCulture) : ">=15000";
        Console.WriteLine($"排队结果 类别={kind} 成功={successful.Length} 未发={expired} 在途取消={canceled} 迟到={late} " +
            $"等待P95毫秒={wait} 全程P95毫秒={total}");
    }
}
