using System.Diagnostics;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    // 只计本轮追加且已成功加工的详情，排除存量与仅投递的原文。
    private Task<long> SearchProgressAsync(int rows) => ScalarAsync<long>($"""
        SELECT count(*) FROM processed_article WHERE detail_id>{rows} AND status='success'
        """);

    /// <summary>固定语料和请求期限。只读及带写阶段都逐档清空，避免上一档的超时堆积进入下一档。</summary>
    private async Task MeasurePressureAsync(HttpClient http, int rows, string connection)
    {
        // 不同无命中词在写入期间仍应返回精确零值。大库用中间档区分响应变慢和超过期限。
        const string word = "未收录长检索词";
        int[] counts = rows == 600 ? [3] : [12, 24, 36, 48, 60];
        async Task SeriesAsync(bool writing)
        {
            var before = await SearchProgressAsync(rows);
            foreach (var count in counts)
            {
                // 每档交替两个范围的先后顺序。天数为零沿用原测量的不限日期约定。
                foreach (var days in count % 24 == 0 ? new[] { 0, 90 } : new[] { 90, 0 })
                {
                    var prior = await SearchProgressAsync(rows);
                    await SearchBurstAsync(http, word, days, 0, count, true, sample: true);
                    var completed = await SearchProgressAsync(rows) - prior;
                    Console.WriteLine($"档位核对 带写={writing} 天={days} 并发={count} 期间加工={completed}");
                    if (!writing)
                    {
                        Assert.AreEqual(0L, completed);
                    }
                }
            }
            if (writing && rows == 300000)
            {
                Assert.IsGreaterThan(before, await SearchProgressAsync(rows), "压力窗口内没有加工提交");
            }
        }

        await CheckSearchAsync(http, word + "0", 90, 0, _ct);
        await CheckSearchAsync(http, word + "0", 0, 0, _ct);
        await SeriesAsync(false);
        await WithSearchWriterAsync(http, rows, connection, () => SeriesAsync(true));
    }

    /// <summary>带写档统一使用同一投递节奏，测量前确认加工可用，结束后核对停投时已开始的尾批。</summary>
    private async Task WithSearchWriterAsync(HttpClient http, int rows, string connection, Func<Task> measure)
    {
        // 第一篇为九月的证监会稿件，不会改变一月持锁取消用例的期望总数。新键复用母本字节。
        var item = new Listing(new Uri(await ScalarAsync<string>("SELECT fetch_url FROM data_detail WHERE id=1")),
            await ScalarAsync<byte[]>("SELECT raw FROM data_source WHERE id=1"));
        var raw = await ScalarAsync<byte[]>("SELECT raw FROM data_detail WHERE id=1");
        var store = new RoundRepository(connection);
        var round = await StartLoadRoundAsync(store, 1);
        await using var worker = new TestService("process", connection, "--watch", "1", "--limit", "100");
        using var stop = new CancellationTokenSource();
        var writer = WriteDuringSearchAsync(store, round, item, raw, stop.Token);
        int sent;
        try
        {
            await UntilAsync("带写预热", $"SELECT EXISTS(SELECT FROM processed_article WHERE detail_id>{rows} AND status='success')");
            await CancelSearchAsync(http, rows);
            await measure();
        }
        finally
        {
            await stop.CancelAsync();
            sent = await writer;
        }
        Assert.AreEqual(1, await store.FinishAsync(round.Dispatch, null, _ct));
        await UntilAsync("停投后全部加工", $"SELECT count(*)={sent} FROM processed_article WHERE detail_id>{rows} AND status='success'");
        Assert.AreEqual((long)sent, await ScalarAsync<long>($"""
            SELECT count(*) FROM data_detail d JOIN data_source s ON s.id=d.source_id JOIN processed_article a ON a.detail_id=d.id
            WHERE d.id>{rows} AND s.channel_id=1 AND s.record_key=d.record_key AND s.exec_status='success'
                AND d.raw=(SELECT raw FROM data_detail WHERE id=1) AND a.input_update_time=d.update_time
                AND a.source_url=d.fetch_url AND a.published_at IS NOT NULL
            """));
        Assert.AreEqual((long)rows + sent, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual((long)rows + sent, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual((long)rows + sent, await ScalarAsync<long>("SELECT count(*) FROM processed_article"));
        await CheckSearchAsync(http, "", 0, rows + sent, _ct);
        Console.WriteLine($"增量写入核对 新增={sent} 加工={await SearchProgressAsync(rows)}");
    }

    /// <summary>每批五条，提交后再等一秒。关闭时做完已开始的批次，不把该负载当作固定速率吞吐测试。</summary>
    private async Task<int> WriteDuringSearchAsync(RoundRepository store, ChannelRound round, Listing item, byte[] raw,
        CancellationToken stop)
    {
        var sent = 0;
        const int batch = 5;
        var elapsed = Stopwatch.StartNew();
        while (!stop.IsCancellationRequested)
        {
            Assert.IsLessThanOrEqualTo(ChannelRound.ScanLimit, sent + batch);
            await AddSamplesAsync(store, round, item, sent + 1, batch);
            for (var i = 0; i < batch; i++)
            {
                await SaveSampleAsync(store, round, item.Address, raw);
                sent++;
            }
            await Task.Delay(1000, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        Console.WriteLine($"增量投递 毫秒={elapsed.ElapsedMilliseconds} 详情={sent}");
        return sent;
    }
}
