using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KSpider.Crawler.Tests.SearchAdmission;
using static KSpider.Crawler.Tests.SearchClientLoad;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    private readonly record struct ClientResult(Query Query, Observation Timing, long BusyTicks);
    private static readonly bool[] ClientDistributions = [false, true];

    /// <summary>所有客户端连接同一实例，保留同一份加工负载。两轮逆序运行各方案，减少固定档序的影响。</summary>
    private async Task MeasureClientsAsync(HttpClient[] clients, int rows)
    {
        // 每个词的两个日期范围都要单独验过，不能用突发全超时掩盖样文或查询错误。
        foreach (var q in Burst(false).DistinctBy(q => (q.Word, q.Days)))
        {
            await CheckSearchAsync(clients[q.Client], q.Word, q.Days, q.Expected(rows), _ct, q.Offset);
        }
        var runs = (from skew in ClientDistributions from plan in Enum.GetValues<Plan>() select (skew, plan)).ToArray();
        for (var pass = 1; pass <= 2; pass++)
        {
            foreach (var (skew, plan) in pass == 1 ? runs : runs.Reverse())
            {
                await MeasureClientBurstAsync(clients, rows, pass, skew, plan);
            }
        }
    }

    private async Task MeasureClientBurstAsync(HttpClient[] clients, int rows, int pass, bool skew, Plan plan)
    {
        var sequence = Burst(skew).ToArray();
        using var slots = new Slots(plan);
        var before = await SearchProgressAsync(rows);
        var wall = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        async Task<ClientResult> SendAsync(Query query)
        {
            var client = clients[query.Client];
            long busy = 0;
            // 与排队期限分开计时。未发出为零，取消在途请求仍要计入读取消耗。
            var timing = await ReadAsync(slots.For(query), watch, TimeSpan.Zero, client.Timeout, async ct =>
            {
                var start = watch.Elapsed.Ticks;
                try
                {
                    await CheckSearchAsync(client, query.Word, query.Days, query.Expected(rows), ct, query.Offset);
                }
                finally
                {
                    busy = watch.Elapsed.Ticks - start;
                }
            }, _ct);
            return new ClientResult(query, timing, busy);
        }

        var pending = Task.WhenAll(sequence.Select(SendAsync));
        var sampling = SampleSearchPeakAsync(pending);
        ClientResult[] results;
        int peak;
        try
        {
            results = await pending;
            watch.Stop();
        }
        finally
        {
            peak = await sampling;
        }
        Assert.IsLessThan(1000d, Math.Abs((DateTimeOffset.UtcNow - wall - watch.Elapsed).TotalMilliseconds), "多端时钟偏移");
        Assert.AreEqual(12, slots.Available);
        var drain = await WaitForSearchAsync(false);
        var added = await SearchProgressAsync(rows) - before;
        if (rows == 300000)
        {
            Assert.IsGreaterThan(0L, added, "多端档内没有加工提交");
        }
        // 三个独立连接池分别重查本端宽日期首词，验证期限耗尽后仍能重新取得正确快照。
        long retry = 0;
        foreach (var q in sequence.Where(q => !q.Narrow).DistinctBy(q => q.Client))
        {
            retry = Math.Max(retry, await CheckSearchAsync(clients[q.Client], q.Word, q.Days, q.Expected(rows), _ct, q.Offset));
        }

        // 用请求实际占用的时间积分，包含开始与尾部空闲。数据库取消尚未生效的时间另由排空指标说明。
        var capacity = watch.Elapsed.Ticks * 12;
        var idle = capacity - results.Sum(r => r.BusyTicks);
        Assert.IsGreaterThanOrEqualTo(0L, idle);
        Assert.HasCount(90, results);
        if (rows == 600)
        {
            Assert.IsTrue(results.All(x => x.Timing.Result == Outcome.Success));
        }
        Console.WriteLine(FormattableString.Invariant(
            $"多端档 轮={pass} 偏载={skew} 分配={plan} 耗时毫秒={watch.ElapsedMilliseconds} 空闲百分比={100d * idle / capacity:F2} 活动峰值={peak} 排空毫秒={drain} 重查最慢毫秒={retry} 期间加工={added}"));
        foreach (var client in results.GroupBy(r => r.Query.Client).OrderBy(g => g.Key))
        {
            ReportClients($"客户端={client.Key}", client);
        }
        foreach (var cell in results.GroupBy(r => (r.Query.Days, r.Query.Word, r.Query.Hits)))
        {
            ReportClients($"天={cell.Key.Days} 词={cell.Key.Word} 母本命中={cell.Key.Hits}", cell);
        }
    }

    // 同一批结果分别按客户端和查询条件汇总，未发请求的等待按整个期限计入。
    private static void ReportClients(string label, IEnumerable<ClientResult> group)
    {
        var items = group.ToArray();
        int Count(Outcome state) => items.Count(x => x.Timing.Result == state);
        var delivered = items.Where(x => x.Timing.Result == Outcome.Success).ToArray();
        Console.WriteLine($"多端结果 {label} 总数={items.Length} 成功={delivered.Length} 单日成功={delivered.Count(x => x.Query.Narrow)} " +
            $"未发={Count(Outcome.BeforeSend)} 在途取消={Count(Outcome.CanceledInFlight)} 迟到={Count(Outcome.LateResponse)} " +
            $"最久等待毫秒={items.Max(x => x.Timing.WaitMs)} 最久已发等待毫秒={items.Where(x => x.Timing.Result != Outcome.BeforeSend).Select(x => x.Timing.WaitMs).DefaultIfEmpty(-1).Max()}");
    }
}
