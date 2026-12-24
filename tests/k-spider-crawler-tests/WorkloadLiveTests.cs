using System.Net;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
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
