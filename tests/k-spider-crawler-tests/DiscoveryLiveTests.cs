using System.Net;
using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>第二页失败保留前页并允许异域回填，重派重新扫描滚动后的首页，跨页重复不占新配额。</summary>
    [TestMethod]
    public async Task FailedPagePreservesSavedLinksAcrossRedispatch()
    {
        var task = await DispatchAsync("skip");
        var rule = RuleTests.Mixed with { BatchLimit = 1, DiscoveryLimit = 3 };
        var snapshot = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip", rule);
        await using var command = new NpgsqlCommand("""
            UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
            """, _db);
        command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
        await command.ExecuteNonQueryAsync(_ct);
        var page = RuleTests.Sina("roll_page1.json");
        var next = RuleTests.Sina("roll_page2.json");
        var restarted = false;
        var requests = new List<Uri>();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var url = request.RequestUri!;
            requests.Add(url);
            if (!restarted && url == rule.Page(2))
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            var raw = url.Host == rule.DetailHost ? RuleTests.Sina("detail.html") : restarted ? next : page;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        var domains = new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]);
        using var gateway = new HttpGateway(client, TimeProvider.System, domains);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.AreEqual(3L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT source_id FROM data_detail"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT extra @> '{"completed_pages":1,"failed_page":2,"list_complete":false,"listed":3,"list_stop_reason":"read_error"}' FROM sys_task
            """));
        await ExecuteAsync("""
            UPDATE sys_task SET status='pushed',extra=extra || '{"dispatch_token":"next"}';
            UPDATE sys_host_cooldown SET cooldown_until=now()-interval '1 second' WHERE last_error IS NOT NULL;
            """);
        restarted = true;
        requests.Clear();
        var replacement = task with { Token = "next" };
        Assert.IsTrue(await _store.ClaimAsync(replacement, _ct));
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() => _store.RecordFailedPageAsync(task, 1, _ct));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT NOT (extra ? 'list_stop_reason') FROM sys_task"));
        using var second = new HttpGateway(client, TimeProvider.System, domains);
        await new RoundEngine(new ChannelBindings(_registry), second, new RoundRepository(_connectionString)).RunAsync(replacement, _ct);
        Assert.AreEqual(rule.Page(1), requests[0]);
        Assert.AreEqual(6L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT max(source_id) FROM data_detail"));
        var parser = new JsonRuleParser();
        var unique = new[] { page, next }.Sum(raw => parser.Read(raw, rule, rule.Page(1)).DistinctBy(x => x.Address).Count());
        Assert.AreEqual(unique - 6, await ScalarAsync<int>("SELECT (extra->>'unlisted')::int FROM sys_task"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT NOT (extra ? 'failed_page') AND extra @> '{"completed_pages":2,"list_complete":true,"listed":6}'
            FROM sys_task
            """));
    }

    /// <summary>真实两页先保存全部不同链接。次轮列表滚动后仍可恢复上次未抓详情的资源。</summary>
    [TestMethod]
    public async Task DiscoveryPersistsBeyondOneDetailAndSurvivesRestart()
    {
        var rule = RuleTests.Mixed with { DiscoveryLimit = 10000, BatchLimit = 1 };
        var parser = new JsonRuleParser();
        var pages = new[] { RuleTests.Sina("roll_page1.json"), RuleTests.Sina("roll_page2.json") };
        var rows = pages.SelectMany((body, i) => parser.Read(body, rule, rule.Page(i + 1)))
            .DistinctBy(r => r.Address).ToArray();
        Assert.IsTrue(rows.Length > 50);
        var fetched = new List<Uri>();
        var pass = 0;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var url = request.RequestUri!;
            byte[] body;
            if (url.Host == rule.Page(1).Host)
            {
                body = pass == 0 && url == rule.Page(1) ? pages[0] : pages[1];
            }
            else
            {
                fetched.Add(url);
                body = RuleTests.Sina("detail.html");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]));
        for (; pass < 2; pass++)
        {
            var task = await DispatchAsync("skip");
            var snapshot = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip", rule);
            await using var command = new NpgsqlCommand("""
                UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
                WHERE id=@id
                """, _db);
            command.Parameters.AddWithValue("id", task.Id);
            command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
            await command.ExecuteNonQueryAsync(_ct);
            var store = new RoundRepository(_connectionString);
            Assert.IsTrue(await store.ClaimAsync(task, _ct));
            await new RoundEngine(new ChannelBindings(_registry), gateway, store).RunAsync(task, _ct);
            Assert.AreEqual(1, await store.FinishAsync(task, null, _ct));
            Assert.AreEqual(rows.Length, await ScalarAsync<int>("SELECT count(*)::int FROM data_source"));
            Assert.AreEqual(pass + 1, await ScalarAsync<int>("SELECT count(*)::int FROM data_detail"));
            Assert.IsFalse(await ScalarAsync<bool>("SELECT bool_or((extra->'crawl') ? 'discovery_limit') FROM data_source"));
            Assert.AreEqual(rows.Length - pass - 1, await ScalarAsync<int>("SELECT count(pending_since)::int FROM data_source"));
            Assert.AreEqual(pass == 0 ? rows.Length : 0, await ScalarAsync<int>("SELECT (extra->>'listed')::int FROM sys_task ORDER BY id DESC LIMIT 1"));
            Assert.AreEqual(0, await ScalarAsync<int>("SELECT (extra->>'unlisted')::int FROM sys_task ORDER BY id DESC LIMIT 1"));
        }
        CollectionAssert.AreEqual(rows.Take(2).Select(r => r.Address).ToArray(), fetched.ToArray());
        CollectionAssert.AreEqual(rows.Last().Raw, await ScalarAsync<byte[]>("SELECT raw FROM data_source ORDER BY id DESC LIMIT 1"));
    }

    /// <summary>卡在扫描边界时能写满默认预算，不对未扫描的部分推测遗漏数。</summary>
    [TestMethod]
    public async Task FullDiscoveryWindowReportsScanBoundary()
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var rule = RuleTests.Mixed with { DiscoveryLimit = 10000, BatchLimit = 20 };
        round = round with { Limit = 20, Source = "web.json.list", Detail = "web.html.detail", Crawl = rule };
        // 仓储容量用例只扩展去重键，条目原文取自已登记的响应，不发起网络请求。
        var sample = new JsonRuleParser().Read(RuleTests.Sina("roll_page1.json"), rule, rule.Page(1)).First();
        var rows = Enumerable.Range(1, 10000)
            .Select(i => sample with { Address = new Uri(sample.Address, $"?item={i}") }).ToArray();
        Assert.AreEqual(10000, await _store.SaveListAsync(round, "web", rows, _ct));
        Assert.AreEqual(10000L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='pending'"));
        using var report = JsonDocument.Parse(await ScalarAsync<string>("SELECT extra::text FROM sys_task"));
        Assert.IsTrue(report.RootElement.GetProperty("scan_capped").GetBoolean());
        Assert.IsTrue(report.RootElement.GetProperty("discovery_limit_hit").GetBoolean());
        Assert.AreEqual(0, report.RootElement.GetProperty("unlisted").GetInt32());
    }

    /// <summary>同一集合分轮回补，已登记的键不消耗预算，准确区分恰好满额和超额。</summary>
    [TestMethod]
    public async Task DiscoveryCountsOnlyNewKeysAndClearsPressure()
    {
        var rows = new JsonRuleParser().Read(RuleTests.Sina("roll_page1.json"), RuleTests.Mixed, RuleTests.Mixed.Page(1))
            .DistinctBy(r => r.Address).Take(4).ToArray();
        Assert.HasCount(4, rows);
        foreach (var (written, missed, hit) in new[] { (2, 2, true), (2, 0, true), (0, 0, false) })
        {
            var task = await DispatchAsync("skip");
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            var round = await _store.LoadAsync(task, _ct);
            var rule = RuleTests.Mixed with { DiscoveryLimit = 2 };
            round = round with { Source = "web.json.list", Detail = "web.html.detail", Crawl = rule };
            Assert.AreEqual(written, await _store.SaveListAsync(round, "web", rows, _ct));
            using var report = JsonDocument.Parse(await ScalarAsync<string>("SELECT extra::text FROM sys_task ORDER BY id DESC LIMIT 1"));
            Assert.AreEqual(missed, report.RootElement.GetProperty("unlisted").GetInt32());
            Assert.AreEqual(hit, report.RootElement.GetProperty("discovery_limit_hit").GetBoolean());
            Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));
        }
        Assert.AreEqual(4L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
    }

    /// <summary>首条长期置顶时，先前被中断而留下的第二条也应获得下一轮唯一的详情名额。</summary>
    [TestMethod]
    public async Task OlderPendingPrecedesRefreshedPinnedItem()
    {
        var items = new ReleaseParser().ReadList(ReleaseTests.Fixture("list")).Take(2).ToArray();
        var task = await DispatchAsync("overwrite");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        Assert.AreEqual(2, await _store.SaveListAsync(round with { Limit = 2 }, "stats.zxfb", items, _ct));
        var first = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(first);
        Assert.AreEqual(1L, first.Id);
        await _store.SaveDetailAsync(task, first, items[0].Address, ReleaseTests.Fixture("detail"), _ct);
        Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));

        // 新持有者重新保存了第一条，第二条仍然保留上轮的更早排队时间。
        var next = await DispatchAsync("overwrite");
        Assert.IsTrue(await _store.ClaimAsync(next, _ct));
        var current = await _store.LoadAsync(next, _ct);
        Assert.AreEqual(1, await _store.SaveListAsync(current, "stats.zxfb", items, _ct));
        var pending = await _store.TakeAsync(current, _ct);
        Assert.IsNotNull(pending);
        Assert.AreEqual(2L, pending.Id);
        CollectionAssert.AreEqual(items[1].Raw, pending.Raw);
        // 游标次序是时间、编号。第二项的编号可以更小，中途失败的行不应在同轮再次出现。
        var start = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=2");
        await _store.FailAsync(next, pending, "内容异常", _ct);
        await ExecuteAsync("UPDATE data_source SET extra=extra-'next_retry_at' WHERE id=2");
        var pinned = await _store.TakeAsync(current, _ct, pending);
        Assert.IsNotNull(pinned);
        Assert.AreEqual(1L, pinned.Id);
        Assert.IsNull(await _store.TakeAsync(current, _ct, pinned));
        Assert.AreEqual(start, await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=2"));
    }
}
