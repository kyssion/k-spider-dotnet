using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    // 词表固定轮转。零命中、常见字、短词、长词、低频双字和字面通配符各占一档。
    private static readonly string[] Keywords = ["未收录长检索词", "中", "市场", "统计局", "美光", "%"];

    /// <summary>收齐并发读写及停写后的尾批，结果核对不能与后台投递争用本例的资源。</summary>
    private sealed record LoadWindow(List<Snapshot> Samples, Reading[] Readings, int Replays, long Restart, long Drain, long Lag);

    /// <summary>投递、读接口和采样共享起点。无论哪一步失败，都先等待已发起的读写退出。</summary>
    private async Task<LoadWindow> RunWindowAsync(Load load, RoundRepository store, List<StreamInput> inputs,
        TestService worker, HttpClient http)
    {
        // 部分系统休眠期间单调计时暂停，数据库提交时间仍按墙钟推进。两者分离会制造虚假的低吞吐。
        var started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        long clockDrift = 0;
        void CheckClock()
        {
            var offset = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds - watch.ElapsedMilliseconds;
            clockDrift = Math.Max(clockDrift, Math.Abs(offset));
            Assert.IsTrue(clockDrift < 1000, $"墙钟与单调计时偏差 {clockDrift} 毫秒，请在连续运行的主机上复测");
        }
        var reads = new List<Task<Reading>>();
        var samples = new List<Snapshot>();
        long restart = 0;
        var replayCount = 0;
        // 投递按固定时刻推进，接口请求异步重叠。独立统计实际入库，不能把投递器自身迟到误作加工饱和。
        var feed = FeedAsync(store, inputs, load, watch);
        try
        {
            for (var second = 0; second < load.Duration; second++)
            {
                await PaceAsync(watch, second * 1000);
                if (second == load.StopAt)
                {
                    await worker.StopAsync();
                }
                if (load.Outage > 0 && second == load.StopAt + load.Outage)
                {
                    restart = watch.ElapsedMilliseconds;
                    worker.Start();
                }
                if (second % load.ReplayEvery == 0)
                {
                    using var receipt = await http.PostAsJsonAsync("article-jobs",
                        new { fromId = 1, toId = 20, requestId = Guid.NewGuid() }, _ct);
                    Assert.AreEqual(HttpStatusCode.Accepted, receipt.StatusCode);
                    replayCount++;
                }
                var word = load.Sample == "corpus" ? Keywords[second % Keywords.Length] : "absent-m21";
                reads.Add(ReadLoadAsync(http, inputs, word));
                await PaceAsync(watch, (second + 1) * 1000 - 40);
                samples.Add(await SampleAsync(load.Rows, watch));
                CheckClock();
            }
        }
        finally
        {
            await Task.WhenAll(reads.Cast<Task>().Append(feed));
        }
        var lag = await feed;
        var latencies = await Task.WhenAll(reads);
        CheckTiming(load, samples, lag, restart);
        var expected = load.Rows + load.Duration * load.Rate;
        foreach (var input in inputs)
        {
            Assert.AreEqual(1, await store.FinishAsync(input.Fresh.Dispatch, null, _ct));
            Assert.AreEqual(1, await store.FinishAsync(input.History.Dispatch, null, _ct));
        }
        // 与持续投递下的恢复时间分开，停写后必须能核对每条原文和所有重放。
        // 默认时限保持不变。慢轮询档另外容纳四次唤醒，超过预算的积压按失败处理。
        await UntilAsync("停写后文章与重放全部完成", $"""
            SELECT (SELECT count(*) FROM processed_article)={expected}
                AND NOT EXISTS(SELECT FROM sys_article_job WHERE kind='replay' AND status<>'completed')
            """, load.Watch == 1 ? 0 : 4 * load.Watch);
        CheckClock();
        var drain = Math.Max(0, watch.ElapsedMilliseconds - load.Duration * 1000);
        Console.WriteLine($"墙钟最大偏差毫秒 {clockDrift}");
        return new LoadWindow(samples, latencies, replayCount, restart, drain, lag);
    }

    private static async Task PaceAsync(Stopwatch watch, int target)
    {
        if (target > watch.ElapsedMilliseconds)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, target - watch.ElapsedMilliseconds)));
        }
    }

    private async Task<long> FeedAsync(RoundRepository store, List<StreamInput> inputs, Load load, Stopwatch watch)
    {
        // 单链保留旧基线。并发档只拆开不同渠道，同一轮仍串行领取，慢来源不能拖住其他链。
        var writers = load.Sample is "mixed-concurrent" or "corpus" ? inputs.Count : 1;
        var lags = await Task.WhenAll(Enumerable.Range(0, writers).Select(first =>
            FeedGroupsAsync(store, inputs, load, watch, first, writers)));
        return lags.Max();
    }

    private async Task<long> FeedGroupsAsync(RoundRepository store, List<StreamInput> inputs, Load load, Stopwatch watch,
        int first, int stride)
    {
        long lag = 0;
        // 按全局组号分配四条新发现、一条历史待办。每组仍在原定下一组时刻验收，不能按并发数放宽。
        for (var i = first; i < load.History; i += stride)
        {
            await PaceAsync(watch, i * 5000 / load.Rate);
            var input = inputs[i % inputs.Count];
            await AddSamplesAsync(store, input.Fresh, input.Item, i / inputs.Count * 4 + 1, 4);
            for (var j = 0; j < 5; j++)
            {
                // 低速时若整组瞬间投递会高估队龄，每条按预定绝对时刻独立核对迟到。
                var target = (i * 5 + j) * 1000 / load.Rate;
                if (load.Rate < 5)
                {
                    await PaceAsync(watch, target);
                }
                await SaveSampleAsync(store, j == 4 ? input.History : input.Fresh, input.Item.Address, input.Raw);
                if (load.Rate < 5)
                {
                    lag = Math.Max(lag, watch.ElapsedMilliseconds - target);
                }
            }
            lag = Math.Max(lag, watch.ElapsedMilliseconds - (i + 1) * 5000 / load.Rate);
        }
        return lag;
    }

    /// <summary>按墙钟对照成功详情和增量结果，停机期间仍采样，不沿用停机前的心跳。</summary>
    private sealed record Snapshot(long Ms, long Arrived, long Pending, long AgeMs, long Replays, long Cycle, long Batch,
        long Remaining, long HeartbeatMs, long? TransactionMs, long? CommitMs);

    private async Task<Snapshot> SampleAsync(int rows, Stopwatch watch)
    {
        await using var command = new NpgsqlCommand("""
            SELECT count(*),count(*) FILTER(WHERE a.id IS NULL),
                coalesce(extract(epoch FROM now()-min(d.update_time) FILTER(WHERE a.id IS NULL))*1000,0)::bigint,
                (SELECT count(*) FROM sys_article_job WHERE kind='replay' AND status<>'completed'),
                j.id,j.succeeded,j.pending_count,(extract(epoch FROM j.update_time)*1000)::bigint,j.elapsed_ms,
                (extract(epoch FROM j.committed)*1000)::bigint
            FROM data_detail d LEFT JOIN processed_article a ON a.detail_id=d.id
            CROSS JOIN (
                SELECT id,succeeded,pending_count,update_time,
                    CASE WHEN current_setting('track_commit_timestamp')='on'
                        THEN (extract(epoch FROM pg_xact_commit_timestamp(xmin)-create_time)*1000)::bigint END AS elapsed_ms,
                    CASE WHEN current_setting('track_commit_timestamp')='on'
                        THEN pg_xact_commit_timestamp(xmin) END AS committed
                FROM sys_article_job WHERE kind='incremental' ORDER BY id DESC LIMIT 1
            ) j
            WHERE d.id>@rows GROUP BY j.id,j.succeeded,j.pending_count,j.update_time,j.elapsed_ms,j.committed
            """, _db);
        command.Parameters.AddWithValue("rows", rows);
        var at = watch.ElapsedMilliseconds;
        await using var reader = await command.ExecuteReaderAsync(_ct);
        Assert.IsTrue(await reader.ReadAsync(_ct));
        return new Snapshot(at, reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
            reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7),
            reader.IsDBNull(8) ? null : reader.GetInt64(8), reader.IsDBNull(9) ? null : reader.GetInt64(9));
    }

    private sealed record Reading(string Word, long Search, long Operations, long Total);

    private async Task<Reading> ReadLoadAsync(HttpClient http, List<StreamInput> inputs, string word = "absent-m21")
    {
        // 两个独立读者同时发起。无命中仍需全文检索及精确总数，巡检同时核对只读到期影响。
        long total = 0;
        var watch = Stopwatch.StartNew();
        async Task<long> ReadAsync(string path)
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync(path, _ct));
            var ms = watch.ElapsedMilliseconds;
            if (path == "operations")
            {
                foreach (var input in inputs)
                {
                    var channel = doc.RootElement.GetProperty("channels").EnumerateArray().Single(c =>
                        c.GetProperty("channelId").GetInt64() == input.Fresh.ChannelId);
                    foreach (var key in new[] { "expiredSources", "affectedDetails", "affectedArticles" })
                    {
                        Assert.AreEqual(input.Expired, channel.GetProperty(key).GetInt32(), key);
                    }
                }
            }
            else
            {
                total = doc.RootElement.GetProperty("total").GetInt64();
                if (word is "absent-m21" or "未收录长检索词")
                {
                    Assert.AreEqual(0L, total);
                }
                else
                {
                    Assert.IsTrue(total > 0, word);
                }
                Assert.AreEqual((int)Math.Min(20, total), doc.RootElement.GetProperty("items").GetArrayLength(), word);
            }
            return ms;
        }
        var pair = await Task.WhenAll(ReadAsync("articles?pageSize=20&q=" + Uri.EscapeDataString(word)), ReadAsync("operations"));
        return new Reading(word, pair[0], pair[1], total);
    }
}
