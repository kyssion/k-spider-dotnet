using System.Net;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>先把同页新浪条目排到同一时刻，再切回内置渠道，确保历史详情只能靠自己的快照领取。</summary>
    private async Task<List<Listing>> SeedBackfillAsync(int count)
    {
        var rule = RuleTests.Mixed with { DiscoveryLimit = 100 };
        var history = await ClaimMixedAsync(rule);
        var rows = new JsonRuleParser().Read(RuleTests.Sina("roll_page2.json"), rule, rule.Page(2)).Take(count).ToList();
        Assert.AreEqual(count, await _store.SaveListAsync(await _store.LoadAsync(history, _ct), "web", rows, _ct));
        await ExecuteAsync("UPDATE sys_task SET status='abandoned'");
        return rows;
    }

    /// <summary>缺适配器与缺域名共用推迟上限。核对到边界即停，未领条目不提前标记，下一轮仍能补领。</summary>
    [TestMethod]
    [DataRow(31, 31, 1)]
    [DataRow(32, 32, 0)]
    [DataRow(33, 32, 0)]
    public async Task BackfillDeferralsStopAtBoundary(int count, int marked, int details)
    {
        var rows = await SeedBackfillAsync(count);
        await ExecuteAsync("UPDATE data_source SET detail_adapter='missing.detail' WHERE id%2=0");
        var queued = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1");
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ReleaseTests.Fixture(request.RequestUri == ReleaseList.Home ? "list" : "detail")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        async Task RunAsync()
        {
            var task = await DispatchAsync("skip");
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            await engine.RunAsync(task, _ct);
        }
        await RunAsync();
        Assert.AreEqual(1 + details, handler.Calls);
        Assert.AreEqual((long)details, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual((long)marked, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE extra ? 'wait_host'"));
        Assert.AreEqual(rows[0].Address.Host, await ScalarAsync<string>("SELECT extra->>'wait_host' FROM data_source WHERE id=1"));
        Assert.AreEqual("", await ScalarAsync<string>("SELECT extra->>'wait_host' FROM data_source WHERE id=2"));
        Assert.AreEqual((long)marked, await ScalarAsync<long>("SELECT max(id) FROM data_source WHERE extra ? 'wait_host'"));
        if (details == 0)
        {
            await ExecuteAsync("UPDATE sys_task SET status='abandoned' WHERE status='running'");
            await RunAsync();
            Assert.AreEqual(3, handler.Calls);
        }
        Assert.AreEqual(count + 1L, await ScalarAsync<long>("SELECT source_id FROM data_detail"));
        Assert.AreEqual((long)count, await ScalarAsync<long>("""
            SELECT count(*) FROM data_source WHERE exec_status='pending' AND extra ? 'wait_host'
                AND retry_queued_at IS NULL AND NOT extra ? 'fail_count'
            """));
        // 第二轮还会发现新的统计局条目，只对比上一渠道的原始排队时间。
        Assert.AreEqual(queued, await ScalarAsync<DateTime>("SELECT min(pending_since) FROM data_source WHERE adapter='web.json.list'"));
        Assert.AreEqual(queued, await ScalarAsync<DateTime>("SELECT max(pending_since) FROM data_source WHERE adapter='web.json.list'"));
    }

    /// <summary>只给一个详情名额。未发送让给异域新稿，实际请求、正文失败与同版拒写均占用本轮名额。</summary>
    [TestMethod]
    [DataRow("cooldown", "pending", 0, 0, 1)]
    [DataRow("sent", "failed", 1, 0, 0)]
    [DataRow("removed", "failed", 1, 0, 0)]
    [DataRow("isolated", "pending", 0, 1, 0)]
    public async Task BackfillChargesOnlyAttempts(string scenario, string status, int failures, int faults, int saved)
    {
        var old = (await SeedBackfillAsync(1)).Single().Address;
        var queued = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source");
        if (scenario == "cooldown")
        {
            var token = await _store.AcquireHostAsync(old.Host, _ct);
            await _store.ReleaseHostAsync(old.Host, token, "来源响应 HTTP 429", TimeSpan.FromHours(1), null);
        }
        if (scenario == "isolated")
        {
            await ExecuteAsync("ALTER TABLE data_detail ADD CHECK (source_id<>1)");
        }
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var requests = new List<Uri>();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            if (uri == old && scenario != "isolated")
            {
                return new HttpResponseMessage(scenario == "removed" ? HttpStatusCode.Gone : HttpStatusCode.TooManyRequests);
            }
            var raw = uri == old ? RuleTests.Sina("detail.html") : ReleaseTests.Fixture(uri == ReleaseList.Home ? "list" : "detail");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host, old.Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        Task RunAsync() => engine.RunAsync(task, _ct);
        if (scenario == "isolated")
        {
            await Assert.ThrowsExactlyAsync<DetailWriteException>(RunAsync);
            // 延长同版等待，避免依赖测试机能在五秒退避内完成断言。
            await ExecuteAsync("UPDATE sys_detail_fault SET next_attempt_at=now()+interval '1 hour'");
            Assert.AreEqual(2L, (await _store.TakeAsync(await _store.LoadAsync(task, _ct), _ct))?.Id);
        }
        else if (scenario == "removed")
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(RunAsync);
        }
        else
        {
            var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(RunAsync);
            Assert.AreEqual(scenario == "cooldown", SourceFailure.WasDeferred(failure));
            if (scenario == "sent")
            {
                Assert.AreEqual(HttpStatusCode.TooManyRequests, failure.StatusCode);
            }
        }
        CollectionAssert.AreEqual(new[] { ReleaseList.Home, saved == 1 ? First().Address : old }, requests);
        Assert.AreEqual(status, await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=1"));
        Assert.AreEqual(failures, await ScalarAsync<int>("SELECT coalesce((extra->>'fail_count')::int,0) FROM data_source WHERE id=1"));
        Assert.AreEqual(failures == 1, await ScalarAsync<bool>("SELECT extra ? 'next_retry_at' FROM data_source WHERE id=1"));
        Assert.AreEqual(queued, await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1"));
        Assert.AreEqual(failures + faults == 1, await ScalarAsync<bool>("SELECT retry_queued_at IS NOT NULL FROM data_source WHERE id=1"));
        Assert.AreEqual(faults, await ScalarAsync<int>("SELECT coalesce(sum(attempts),0)::int FROM sys_detail_fault"));
        Assert.AreEqual((long)saved, await ScalarAsync<long>("SELECT count(*) FROM data_detail WHERE source_id=2"));
    }

    /// <summary>两站相继失败时，始终报告最早的异常。同站第二条不发请求、不改变排队位置。</summary>
    [TestMethod]
    [DataRow(true, HttpStatusCode.ServiceUnavailable)]
    [DataRow(false, HttpStatusCode.TooManyRequests)]
    public async Task BackfillKeepsFirstFailure(bool listFails, HttpStatusCode expected)
    {
        var history = await SeedBackfillAsync(2);
        var queued = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=2");
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"batch_limit":2}' WHERE status='pushed'""");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var requests = new List<Uri>();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var address = request.RequestUri!;
            requests.Add(address);
            if (!listFails && address == ReleaseList.Home)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ReleaseTests.Fixture("list")) };
            }
            return new HttpResponseMessage(address == history[0].Address ? HttpStatusCode.TooManyRequests : HttpStatusCode.ServiceUnavailable);
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host, history[0].Address.Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
        Assert.AreEqual(expected, error.StatusCode);
        var expectedRequests = new List<Uri> { ReleaseList.Home, history[0].Address };
        if (!listFails)
        {
            expectedRequests.Add(First().Address);
        }
        CollectionAssert.AreEqual(expectedRequests, requests);
        Assert.AreEqual(listFails ? 1L : 2L, await ScalarAsync<long>(
            "SELECT count(*) FROM data_source WHERE exec_status='failed' AND extra->>'fail_count'='1'"));
        Assert.AreEqual(queued, await ScalarAsync<DateTime>("""
            SELECT pending_since FROM data_source WHERE id=2 AND exec_status='pending'
              AND retry_queued_at IS NULL AND NOT extra ? 'fail_count'
            """));
    }

    /// <summary>列表已经失败时，换代或停机仍要立即穿透。旧派发不能回写内容失败或再领下一条。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BackfillStopsOnLostDispatchOrCancellation(bool reassigned)
    {
        var history = await SeedBackfillAsync(2);
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        if (reassigned)
        {
            await ExecuteAsync("""
                CREATE FUNCTION replace_owner() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    UPDATE sys_task SET extra=extra || '{"dispatch_token":"replacement"}' WHERE status='running';
                    RETURN NEW;
                END $$;
                CREATE TRIGGER replace_owner AFTER UPDATE ON data_source
                  FOR EACH ROW WHEN (NEW.exec_status='running') EXECUTE FUNCTION replace_owner()
                """);
        }
        using var stop = new CancellationTokenSource();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            if (request.RequestUri == ReleaseList.Home)
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            Assert.AreEqual(history[0].Address, request.RequestUri);
            stop.Cancel();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina("detail.html")) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host, history[0].Address.Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        Task RunAsync() => engine.RunAsync(task, stop.Token);
        if (reassigned)
        {
            await Assert.ThrowsExactlyAsync<DispatchLostException>(RunAsync);
        }
        else
        {
            await Assert.ThrowsAsync<OperationCanceledException>(RunAsync);
        }
        Assert.AreEqual(reassigned ? 1 : 2, handler.Calls);
        Assert.AreEqual("running,pending", await ScalarAsync<string>("SELECT string_agg(exec_status,',' ORDER BY id) FROM data_source"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE extra ? 'fail_count' OR retry_queued_at IS NOT NULL"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT bool_and(lease_token IS NULL) FROM sys_host_cooldown"));
    }
}
