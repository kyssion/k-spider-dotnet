using System.Net;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>持有队首行锁时验证后项落库和取消。下一轮补领原队首，旧派发不得再写入。</summary>
    [TestMethod]
    public async Task LockedHeadAllowsProgressAndCancellation()
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"batch_limit":2}'::jsonb""");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var items = new ReleaseParser().ReadList(ReleaseTests.Fixture("list"));
        var raw = ReleaseTests.Fixture("detail");
        await _store.SaveListAsync(round, "stats.zxfb", [items[0], items[1]], _ct);
        var queued = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1");
        await using var hold = await _db.BeginTransactionAsync(_ct);
        await ExecuteAsync("SELECT id FROM data_source WHERE id=1 FOR UPDATE");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ready = await _store.TakeAsync(round, deadline.Token);
        Assert.IsNotNull(ready);
        Assert.AreEqual(2L, ready.Id);
        Assert.IsTrue(await _store.SaveDetailAsync(task, ready, items[1].Address, raw, deadline.Token));
        Assert.IsNull(await _store.TakeAsync(round, deadline.Token));
        // 独立连接模拟管理端取消，不能通过持锁连接自己的事务绕过竞争。
        await using var admin = new NpgsqlConnection(_connectionString);
        await admin.OpenAsync(deadline.Token);
        await using var cancel = new NpgsqlCommand("UPDATE sys_task SET status='cancelled' WHERE status='running'", admin);
        Assert.AreEqual(1, await cancel.ExecuteNonQueryAsync(deadline.Token));
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() => _store.TakeAsync(round, deadline.Token));
        await hold.CommitAsync(_ct);
        Assert.AreEqual(queued, await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1 AND exec_status='pending' AND NOT extra ? 'fail_count'"));

        var next = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(next, _ct));
        var resumed = await _store.LoadAsync(next, _ct);
        var first = await _store.TakeAsync(resumed, _ct);
        Assert.IsNotNull(first);
        Assert.AreEqual(1L, first.Id);
        Assert.IsTrue(await _store.SaveDetailAsync(next, first, items[0].Address, raw, _ct));
        Assert.IsNull(await _store.TakeAsync(resumed, _ct));
        Assert.AreEqual("1,2", await ScalarAsync<string>("SELECT string_agg(source_id::text,',' ORDER BY source_id) FROM data_detail"));
    }

    /// <summary>有效占用不能被抢走，也不能拖到整轮过期让异域历史错失名额。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task BusyListYieldsToHistoricalHost(bool lockLease)
    {
        var rule = RuleTests.Mixed;
        var first = await ClaimMixedAsync(rule);
        var old = new JsonRuleParser().Read(RuleTests.Sina("roll_page1.json"), rule, rule.Page(1)).First();
        await _store.SaveListAsync(await _store.LoadAsync(first, _ct), "web", [old], _ct);
        await ExecuteAsync("UPDATE sys_task SET status='abandoned'");
        var host = ReleaseList.Home.Host;
        var token = await _store.AcquireHostAsync(host, _ct);
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"max_runtime_seconds":2}'::jsonb WHERE status='pushed'""");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        // 占用和持有行锁是两个不同的阻塞位置。外部事务必须在验证跨域成功后才结束。
        await using var hold = await _db.BeginTransactionAsync(_ct);
        if (lockLease)
        {
            await ExecuteAsync("SELECT host FROM sys_host_cooldown WHERE lease_token IS NOT NULL FOR UPDATE");
        }
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            Assert.AreEqual(old.Address, request.RequestUri);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina("detail.html")) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([host, old.Address.Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var busy = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
        Assert.IsTrue(SourceFailure.WasDeferred(busy));
        Assert.AreEqual(1, handler.Calls);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_detail WHERE source_id=1"));
        Assert.AreEqual(token, await ScalarAsync<Guid>("SELECT lease_token FROM sys_host_cooldown WHERE lease_token IS NOT NULL"));
        await hold.CommitAsync(_ct);
        await _store.ReleaseHostAsync(host, token, null, null, null);
    }
}
