using System.Net;
using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Kernel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>在两次实际列表请求之间移动首页。重派创建新网关，不保留任何内存中的翻页状态。</summary>
    private async Task<int> ReadFlashWindowAsync(FlashFeed feed, Dispatch task, int insert = 0, bool interrupt = false, int? resume = null)
    {
        var head = resume ?? feed.Total;
        var first = resume.HasValue ? 2 : 1;
        var page = first;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            Assert.IsLessThanOrEqualTo(2, page);
            if (page == 2)
            {
                feed.Publish(insert);
            }
            var current = page++;
            var raw = feed.Read(request.RequestUri!, current, head);
            return interrupt && current == 2
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([feed.Snapshot.Crawl!.Page(1).Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        if (interrupt)
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => engine.RunAsync(task, _ct));
        }
        else
        {
            await engine.RunAsync(task, _ct);
            Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));
        }
        Assert.AreEqual(3 - first, handler.Calls);
        return handler.Calls;
    }

    /// <summary>累计缺口以所有已发稿件为分母，逐键、逐字节核对。两页完成不能当作已覆盖全部稿件。</summary>
    private async Task CheckFlashWindowAsync(FlashFeed feed, Dispatch task, int added, int[] missing,
        int overlap = 0, bool interrupted = false, int reread = 0, Action<string>? observe = null)
    {
        var expected = feed.Expected(missing);
        var count = feed.Total - missing.Length;
        Assert.AreEqual(count, expected.Count);
        Assert.AreEqual((long)count, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual((long)count, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        var pages = interrupted ? 1 : 2;
        // 重派仍累计已提交页，跨代的相同链接由持久键去重，页间重叠只统计同次派发。
        var seen = feed.Size * pages + reread;
        var complete = interrupted ? "false" : "true";
        Assert.IsTrue(await ScalarAsync<bool>($"""
            SELECT (extra->>'completed_pages')::int={pages} AND (extra->>'discovered')::int={seen}
                AND (extra->>'unique_links')::int={seen - overlap} AND (extra->>'added')::int={added}
                AND (extra->>'listed')::int={added} AND (extra->>'list_complete')::boolean={complete}
                AND extra->>'list_stop_reason'='{(interrupted ? "read_error" : "completed")}' FROM sys_task WHERE id={task.Id}
            """), $"任务 {task.Id} 计数与翻页状态");
        await using var sql = new NpgsqlCommand("""
            SELECT s.record_key,d.raw FROM data_source s JOIN data_detail d ON d.source_id=s.id
            WHERE s.record_key=d.record_key AND s.raw=d.raw AND s.exec_status='success' AND d.exec_status='success'
            """, _db);
        await using var reader = await sql.ExecuteReaderAsync(_ct);
        while (await reader.ReadAsync(_ct))
        {
            var key = reader.GetString(0);
            Assert.IsTrue(expected.Remove(key, out var original), key);
            CollectionAssert.AreEqual(JsonSerializer.SerializeToUtf8Bytes(original), reader.GetFieldValue<byte[]>(1), key);
            observe?.Invoke(key);
        }
        Assert.IsEmpty(expected);
        Console.WriteLine($"滚动核对 来源={feed.Name} 任务={task.Id} 发布={feed.Total} 读取={seen} 页间重复={overlap} " +
            $"任务新增={added} 库存={count} 缺口={missing.Length}");
    }

    private async Task SweepFlashAsync(FlashFeed feed, int added, int[] missing, int insert = 0)
    {
        var task = await StartFlashAsync(feed.Snapshot);
        await ReadFlashWindowAsync(feed, task, insert);
        // 页码向后偏移一整页时两页完全相同，再继续偏移时第二页会出现新稿，交集反而缩小。
        var overlap = feed.Cursor ? 0 : Math.Clamp(Math.Min(insert, 2 * feed.Size - insert), 0, feed.Size);
        await CheckFlashWindowAsync(feed, task, added, missing, overlap);
    }

    /// <summary>只用真实任务可见的计数对比两次完整扫描。首次发现和失败、重派不能当作普通相邻窗口。</summary>
    private Task<string> LastTwoFlashCountsAsync() => ScalarAsync<string>("""
        SELECT jsonb_agg(jsonb_build_array(extra->'discovered',extra->'unique_links',extra->'added',
            extra->'listed',extra->'completed_pages',extra->'list_complete') ORDER BY id)::text
        FROM (SELECT id,extra FROM sys_task WHERE status='success' ORDER BY id DESC LIMIT 2) t
        """);

    /// <summary>相邻两次任务计数完全相同，一次刚好覆盖全部稿件，另一次静态重扫仍少最早一条。</summary>
    [TestMethod]
    [DataRow("glh")]
    [DataRow("thsFlash")]
    public async Task FlashRiskIdenticalCountsCanHideOverflow(string name)
    {
        var feed = new FlashFeed(name);
        var window = feed.Total;
        await SweepFlashAsync(feed, window, []);
        feed.Publish(window);
        await SweepFlashAsync(feed, window, []);
        await SweepFlashAsync(feed, 0, []);
        var complete = await LastTwoFlashCountsAsync();

        int[] lost = [feed.Total + 1];
        feed.Publish(window + 1);
        await SweepFlashAsync(feed, window, lost);
        await SweepFlashAsync(feed, 0, lost);
        Assert.AreEqual(complete, await LastTwoFlashCountsAsync());
    }

    /// <summary>同花顺两页间大量插稿，前后相邻窗口各重叠一整页，库内仍可能丢掉中间三条。</summary>
    [TestMethod]
    public async Task FlashRiskOverlapOnBothSidesCanHideGap()
    {
        var feed = new FlashFeed("thsFlash");
        var window = feed.Total;
        await SweepFlashAsync(feed, window, []);
        await SweepFlashAsync(feed, feed.Size, Enumerable.Range(window + feed.Size + 1, feed.Size).ToArray(), window);
        await SweepFlashAsync(feed, feed.Size, []);
        var complete = await LastTwoFlashCountsAsync();

        var lost = Enumerable.Range(feed.Total + 1, 3).ToArray();
        var pending = Enumerable.Range(feed.Total + feed.Size + 4, feed.Size);
        await SweepFlashAsync(feed, feed.Size, [.. lost, .. pending], window + lost.Length);
        await SweepFlashAsync(feed, feed.Size, lost);
        Assert.AreEqual(complete, await LastTwoFlashCountsAsync());
    }

    /// <summary>连续轮按不足一页、整页、临界窗口增长。停采只增加源端稿数，不靠真实睡眠模拟站点速度。</summary>
    [TestMethod]
    [DataRow("glh")]
    [DataRow("thsFlash")]
    public async Task FlashWindowMeasuresOutageOverflow(string name)
    {
        var feed = new FlashFeed(name);
        var window = 2 * feed.Size;
        await SweepFlashAsync(feed, window, []);
        foreach (var increase in new[] { 1, feed.Size, window - 1, window })
        {
            feed.Publish(increase);
            await SweepFlashAsync(feed, increase, []);
        }

        var lost = Enumerable.Range(feed.Total + 1, 5).ToArray();
        feed.Publish(window + lost.Length);
        await SweepFlashAsync(feed, window, lost);
        await SweepFlashAsync(feed, 0, lost);
        feed.Publish(1);
        await SweepFlashAsync(feed, 1, lost);
        // 缺口来自采集窗口，不能混入未加工或加工失败。
        await using var worker = new TestService("process", _connectionString, "--watch", "1", "--limit", "200");
        await UntilAsync("滚动快讯全部加工", $"""
            SELECT count(*)={feed.Total - lost.Length} AND bool_and(a.status='success' AND a.published_at IS NOT NULL
                AND a.input_update_time=d.update_time AND a.source_url=d.fetch_url)
            FROM processed_article a JOIN data_detail d ON a.detail_id=d.id
            """);
    }

    /// <summary>对照有重叠余量与窗口刚满两种起点，区分下一轮能补齐的新头部和已滑出窗口的旧尾部。</summary>
    [TestMethod]
    [DataRow("glh")]
    [DataRow("thsFlash")]
    public async Task FlashWindowTracksInsertBetweenPages(string name)
    {
        var feed = new FlashFeed(name);
        await SweepFlashAsync(feed, feed.Total, []);
        const int insert = 3;
        foreach (var increase in new[] { feed.Size, 2 * feed.Size })
        {
            var previous = feed.Total;
            feed.Publish(increase);
            var pending = Enumerable.Range(feed.Total + 1, insert);
            var lost = feed.Cursor || increase == feed.Size ? [] : Enumerable.Range(previous + 1, insert).ToArray();
            await SweepFlashAsync(feed, increase - lost.Length, [.. pending, .. lost], insert);
            await SweepFlashAsync(feed, insert, lost);
        }
    }

    /// <summary>第二页中断后增加三条，再重派同一任务。下一张任务必须从首页开始并独立对账。</summary>
    [TestMethod]
    [DataRow("glh")]
    [DataRow("thsFlash")]
    public async Task FlashWindowMovesDuringRedispatch(string name)
    {
        var feed = new FlashFeed(name);
        var head = feed.Total;
        var task = await StartFlashAsync(feed.Snapshot);
        await ReadFlashWindowAsync(feed, task, interrupt: true);
        await CheckFlashWindowAsync(feed, task, feed.Size, Enumerable.Range(1, feed.Size).ToArray(), interrupted: true);
        feed.Publish(3);
        var retry = await RedispatchFlashAsync(task);
        await ReadFlashWindowAsync(feed, retry, resume: feed.Cursor ? head : null);
        var missing = Enumerable.Range(feed.Cursor ? head + 1 : 1, 3).ToArray();
        await CheckFlashWindowAsync(feed, retry, head, missing, reread: feed.Cursor ? 0 : feed.Size);
        await SweepFlashAsync(feed, feed.Cursor ? 3 : 0, feed.Cursor ? [] : missing);
    }

    /// <summary>仅在测试库模拟同任务重派。断点和已提交计数必须留在原任务，旧令牌不可再使用。</summary>
    private async Task<Dispatch> RedispatchFlashAsync(Dispatch task)
    {
        await ExecuteAsync($"UPDATE sys_task SET status='pushed',extra=extra||'{{\"dispatch_token\":\"retry\"}}'::jsonb WHERE id={task.Id}");
        var retry = task with { Token = "retry" };
        Assert.IsTrue(await _store.ClaimAsync(retry, _ct));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _store.LoadAsync(task, _ct));
        return retry;
    }
}
