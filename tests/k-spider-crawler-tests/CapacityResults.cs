using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>时间偏差或停机期间出现加工心跳时，拒绝用本轮数据推断恢复速度。</summary>
    private static void CheckTiming(Load load, List<Snapshot> samples, long lag, long restart)
    {
        // 独立保留两种迟到的峰值，即使本轮无效，也能看出偏差来自投递还是采样。
        var samplingLag = samples.Select((sample, i) => sample.Ms - ((i + 1) * 1000 - 40)).Max();
        Assert.IsTrue(lag < 1000 && samplingLag < 1000,
            $"投递最大迟到 {lag} 毫秒，采样最大迟到 {samplingLag} 毫秒，有一项达到一秒，不能据此估计服务吞吐");
        if (restart != 0)
        {
            var offline = samples.GetRange(load.StopAt, load.Outage);
            Assert.AreEqual(1, offline.Select(s => s.Cycle).Distinct().Count(), "停机期间不应新增加工心跳");
            Assert.IsTrue(offline[^1].Pending > 0);
            Assert.IsTrue(samples[^1].Cycle > offline[^1].Cycle, "恢复后应在投递期间继续加工");
        }
    }

    // 停写后用独立字面子串查询核对每个词的精确总数。计时只统计带载请求。
    private async Task CheckKeywordsAsync(HttpClient http, List<StreamInput> inputs, Reading[] readings)
    {
        foreach (var word in Keywords)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM processed_article WHERE strpos(lower(title),lower(@q))>0 OR strpos(lower(body),lower(@q))>0
                """, _db);
            command.Parameters.AddWithValue("q", word);
            var read = await ReadLoadAsync(http, inputs, word);
            Assert.AreEqual((long)(await command.ExecuteScalarAsync(_ct))!, read.Total, word);
            var times = readings.Where(x => x.Word == word).Select(x => x.Search).Order().ToArray();
            if (times.Length > 0)
            {
                Console.WriteLine($"检索核对 {word} 终值={read.Total} 次数={times.Length} P95毫秒={times[(int)Math.Ceiling(times.Length * 0.95) - 1]}");
            }
        }
    }

    /// <summary>从带渠道筛选的检索结果逐篇进入文章和原文，防止重复造数掩盖跨渠道串稿。</summary>
    private async Task CheckProvenanceAsync(HttpClient http, List<StreamInput> inputs)
    {
        foreach (var input in inputs)
        {
            var word = input.Name switch
            {
                "csrc" => "吴清",
                "ths" => "四箭齐发",
                "stats" => "采购经理",
                "sina" => "美光",
                "sina-rich" => "奥多比",
                "nbd" => "动力电池",
                _ => throw new InvalidOperationException("尚未登记阅读核对词"),
            };
            var path = $"articles?pageSize=1&channelId={input.Fresh.ChannelId}&q={Uri.EscapeDataString(word)}";
            var page = await http.GetFromJsonAsync<JsonElement>(path, _ct);
            var item = page.GetProperty("items").EnumerateArray().Single();
            var id = item.GetProperty("id").GetInt64();
            var article = await http.GetFromJsonAsync<JsonElement>($"articles/{id}", _ct);
            Assert.AreEqual(input.Fresh.ChannelId, article.GetProperty("channelId").GetInt64());
            Assert.AreEqual("current", article.GetProperty("inputState").GetString());
            Assert.Contains(word, article.GetProperty("title").GetString()!);
            Assert.AreEqual(item.GetProperty("title").GetString(), article.GetProperty("title").GetString());
            Assert.AreEqual(input.Item.Address.AbsoluteUri, article.GetProperty("sourceUrl").GetString());
            Assert.AreEqual(await ScalarAsync<string>($"SELECT body FROM processed_article WHERE id={id}"),
                article.GetProperty("body").GetString());
            var detail = article.GetProperty("detailId").GetInt64();
            var raw = await http.GetFromJsonAsync<JsonElement>($"raw-data/details/{detail}", _ct);
            Assert.AreEqual(article.GetProperty("sourceId").GetInt64(), raw.GetProperty("sourceId").GetInt64());
            Assert.AreEqual(input.Item.Address.AbsoluteUri, raw.GetProperty("fetchUrl").GetString());
            CollectionAssert.AreEqual(input.Raw, raw.GetProperty("rawBase64").GetBytesFromBase64());
        }
        // 旧版新浪推广语不能再从标题或正文中搜出，原文的逐字节比对在上面完成。
        var noise = await http.GetFromJsonAsync<JsonElement>("articles?q=" + Uri.EscapeDataString("尽在新浪财经APP"), _ct);
        Assert.AreEqual(0L, noise.GetProperty("total").GetInt64());
    }

    // 插入位置是整个实例的计数器。只在独立容量脚本下计量，排除建库、复制存量和建索引。
    private async Task<long?> WalAsync()
    {
        if (Environment.GetEnvironmentVariable("K_SPIDER_CAPACITY") is null)
        {
            return null;
        }
        return await ScalarAsync<long>("SELECT pg_wal_lsn_diff(pg_current_wal_insert_lsn(),'0/0')::bigint");
    }

    private Task<long> StorageAsync() => ScalarAsync<long>("""
        SELECT sum(pg_total_relation_size(oid))::bigint FROM pg_class
        WHERE relnamespace=current_schema()::regnamespace AND relkind='r'
        """);

    private async Task CheckLoadAsync(Load load, List<StreamInput> inputs, int expected, int replays)
    {
        Assert.AreEqual((long)expected, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual((long)expected, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='success'"));
        Assert.AreEqual(load.History, inputs.Sum(input => input.Groups));
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var existing = (load.Rows + inputs.Count - 1 - i) / inputs.Count;
            Assert.AreEqual((long)input.Groups, await ScalarAsync<long>(
                $"SELECT count(*) FROM data_detail WHERE channel_id={input.History.ChannelId}"));
            Assert.AreEqual(existing + 4L * input.Groups, await ScalarAsync<long>(
                $"SELECT count(*) FROM data_detail WHERE channel_id={input.Fresh.ChannelId}"));
        }
        Assert.AreEqual((long)expected, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual((long)expected, await ScalarAsync<long>("""
            SELECT count(*) FROM data_detail d JOIN processed_article a ON a.detail_id=d.id
            JOIN processed_article original ON original.detail_id=(d.channel_id+1)/2
            WHERE a.status='success' AND a.input_update_time=d.update_time AND a.source_url=d.fetch_url
                AND a.source_url=original.source_url
                AND a.parser_code=original.parser_code AND a.parser_version=original.parser_version
                AND a.title=original.title AND a.body=original.body AND a.body<>''
            """));
        Assert.AreEqual((long)replays, await ScalarAsync<long>("""
            SELECT count(*) FROM sys_article_job WHERE kind='replay' AND status='completed'
                AND succeeded=20 AND failed=0 AND skipped=0 AND storage_failures=0
            """));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT NOT EXISTS(SELECT FROM sys_article_fault) AND NOT EXISTS(SELECT FROM sys_detail_fault)
                AND NOT EXISTS(SELECT FROM sys_article_job WHERE failed>0 OR status<>'completed')
            """));
    }

    // 当且仅当连续两个不同的重启后加工批次留有余量、重放追平、待办回落至正常一轮内，才记作带载恢复。
    private static long? RecoveryMs(Load load, List<Snapshot> samples, long restart)
    {
        if (restart == 0)
        {
            return null;
        }
        var index = load.StopAt + load.Outage;
        var last = samples[index - 1].Cycle;
        var healthy = 0;
        foreach (var sample in samples.Skip(index))
        {
            if (sample.Cycle == last)
            {
                continue;
            }
            last = sample.Cycle;
            healthy = sample.Batch > 0 && sample.Batch < load.Limit && sample.Replays == 0 &&
                sample.Pending <= load.Limit && sample.AgeMs <= 2000 ? healthy + 1 : 0;
            if (healthy >= 2)
            {
                return sample.Ms - restart;
            }
        }
        return null;
    }

    private static void PrintLoad(Load load, List<StreamInput> inputs, List<Snapshot> samples, Reading[] latencies,
        long before, long after, long restart, long drain, long lag, long initialCycle, long? walBytes, long freshness)
    {
        static long P95(IEnumerable<long> values) => values.Order().ElementAt((int)Math.Ceiling(values.Count() * 0.95) - 1);
        var window = samples.TakeLast(load.Seconds).ToArray();
        var end = window[^1];
        // 只比较完整加工周期，去掉首个不完整批次。进程重启瞬间的旧心跳也不作为吞吐起点。
        var cycles = window.Where(s => s.Cycle > (restart == 0 ? initialCycle : samples[load.StopAt + load.Outage - 1].Cycle))
            .DistinctBy(s => s.Cycle).ToArray();
        // 增量记录的创建时刻是事务起点，提交时刻取自同一行的 xmin。只测有产出的事务，不能等同于行锁时长。
        var transactions = cycles.Where(s => s.Batch > 0 && s.TransactionMs.HasValue).Select(s => s.TransactionMs!.Value).ToArray();
        // update_time 在心跳语句起点采集，离提交还有复核和历史清理。跨停机的旧心跳不参与相邻间隔。
        var delays = cycles.Where(s => s.CommitMs.HasValue).Select(s => s.CommitMs!.Value - s.HeartbeatMs).ToArray();
        var intervals = cycles.Zip(cycles.Skip(1), (a, b) => b.CommitMs - a.CommitMs)
            .Where(ms => ms.HasValue).Select(ms => ms!.Value).ToArray();
        var elapsed = cycles.Length < 2 ? 0 : cycles[^1].HeartbeatMs - cycles[0].HeartbeatMs;
        double? throughput = elapsed > 0 ? Math.Round(cycles.Skip(1).Sum(s => s.Batch) * 1000d / elapsed, 2) : null;
        // 三等分观察不同批次的变化趋势。极短的联调样本不推算临界点。
        var thirds = cycles.Length < 3 ? null : Enumerable.Range(0, 3).Select(i =>
            Math.Round(cycles[(i * cycles.Length / 3)..((i + 1) * cycles.Length / 3)].Average(s => s.Remaining), 1));
        Console.WriteLine("每秒采样 " + JsonSerializer.Serialize(samples));
        Console.WriteLine("接口耗时毫秒 " + JsonSerializer.Serialize(latencies.Select(x => new { x.Search, x.Operations })));
        Console.WriteLine("混合负载对账完成 " + JsonSerializer.Serialize(new
        {
            load.Sample,
            load.Watch,
            load.ReplayEvery,
            WalBytes = walBytes,
            FreshnessP95Ms = freshness >= 0 ? freshness : (long?)null,
            RawBytes = inputs.Count == 1 ? inputs[0].Raw.Length : (int?)null,
            Sources = inputs.Select(i => new { i.Name, Bytes = i.Raw.Length, Arrived = i.Groups * 5, i.Expired }),
            TransactionP95Ms = transactions.Length > 0 ? P95(transactions) : (long?)null,
            HeartbeatDelayP95Ms = delays.Length > 0 ? P95(delays) : (long?)null,
            HeartbeatIntervalP95Ms = intervals.Length > 0 ? P95(intervals) : (long?)null,
            load.Rows,
            load.Rate,
            load.Limit,
            load.Seconds,
            load.Outage,
            LagMs = lag,
            Output = throughput,
            AfterBatch = cycles.Select(c => c.Remaining),
            Thirds = thirds,
            Full = cycles.Count(c => c.Batch == load.Limit),
            End = end.Pending,
            Peak = samples.Max(s => s.Pending),
            OldestMs = samples.Max(s => s.AgeMs),
            SearchP95Ms = P95(latencies.Select(pair => pair.Search)),
            OperationsP95Ms = P95(latencies.Select(pair => pair.Operations)),
            StartBytes = before,
            GrowthBytes = after - before,
            RestartMs = restart,
            RecoveryMs = RecoveryMs(load, samples, restart),
            DrainMs = drain,
        }));
    }
}
