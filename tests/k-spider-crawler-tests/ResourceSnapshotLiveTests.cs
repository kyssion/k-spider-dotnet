using System.Net;
using System.Text.Json;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Common;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>持久任务使用跨域的混合格式，数据库当前渠道仍是统计局，故能检出误读当前配置。</summary>
    [TestMethod]
    public async Task FrozenMixedRoundPagesAndPersistsExactRawData()
    {
        var task = await DispatchAsync("append");
        var rule = RuleTests.Mixed;
        var snapshot = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip", rule);
        await using var command = new NpgsqlCommand("""
            UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
            """, _db);
        command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
        await command.ExecuteNonQueryAsync(_ct);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var requests = new List<Uri>();
        var detail = RuleTests.Sina("detail.html");
        var page = RuleTests.Sina("roll_page1.json");
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var target = request.RequestUri!;
            requests.Add(target);
            var raw = target == rule.Page(1) ? page :
                target == rule.Page(2) ? RuleTests.Sina("roll_page2.json") : detail;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        var domains = new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]);
        using var gateway = new HttpGateway(client, TimeProvider.System, domains);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        await engine.RunAsync(task, _ct);
        var first = new JsonRuleParser().Read(page, rule, rule.Page(1)).First();
        CollectionAssert.AreEqual(new[] { rule.Page(1), rule.Page(2), first.Address }, requests);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual("skip", await ScalarAsync<string>("SELECT write_mode FROM data_source"));
        Assert.AreEqual("web.json.list", await ScalarAsync<string>("SELECT adapter FROM data_source"));
        Assert.AreEqual(RecordKey.Create("web", 1, first.Address, null), await ScalarAsync<string>("SELECT record_key FROM data_source"));
        Assert.AreEqual("web.html.detail", await ScalarAsync<string>("SELECT adapter FROM data_detail"));
        Assert.AreEqual("success", await ScalarAsync<string>("SELECT exec_status FROM data_source"));
        Assert.AreEqual(rule.ListUrl, await ScalarAsync<string>("SELECT extra->'crawl'->>'list_url' FROM data_source"));
        Assert.AreEqual(first.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        CollectionAssert.AreEqual(first.Raw, await ScalarAsync<byte[]>("SELECT raw FROM data_source"));
        CollectionAssert.AreEqual(detail, await ScalarAsync<byte[]>("SELECT raw FROM data_detail"));
    }

    /// <summary>渠道改配后，历史待办仍须按发现时保存的规则解析详情。</summary>
    [TestMethod]
    public async Task RetryReadsOriginalResourceRuleAfterChannelChanges()
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var rule = RuleTests.Mixed;
        var page = rule.Page(2);
        var old = new JsonRuleParser().Read(RuleTests.Sina("roll_page2.json"), rule, page).First();
        await _store.SaveListAsync(round with
        {
            Source = "web.json.list",
            Detail = "web.html.detail",
            Crawl = rule,
        }, "web", [old], _ct);

        // 列表已切回统计局，本轮单条回填应优先恢复上次中断的资源。
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri == ReleaseList.Home
                ? ReleaseTests.Fixture("list") : RuleTests.Sina("detail.html")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System,
            new CrawlDomains([ReleaseList.Home.Host, rule.DetailHost!]));
        await new RoundEngine(new ChannelBindings(_registry), gateway, _store).RunAsync(task, _ct);
        Assert.AreEqual(old.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        Assert.AreEqual(page.AbsoluteUri, await ScalarAsync<string>("SELECT extra->'crawl'->>'list_url' FROM data_source WHERE id=1"));
        Assert.AreEqual("pending", await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=2"));
    }

    /// <summary>暂时无法执行的历史资源要让出名额，能力恢复后仍能补齐原条目。</summary>
    [TestMethod]
    public async Task IncompatibleHistoryYieldsToHealthyRowsAndRecovers()
    {
        var first = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(first, _ct));
        var round = await _store.LoadAsync(first, _ct);
        var rule = RuleTests.Mixed;
        var old = new JsonRuleParser().Read(RuleTests.Sina("roll_page2.json"), rule, rule.Page(2)).First();
        await _store.SaveListAsync(round with
        {
            Source = "web.json.list",
            Detail = "web.html.detail",
            Crawl = rule,
        }, "web", [old], _ct);
        await ExecuteAsync("UPDATE sys_task SET status='abandoned'");
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri == ReleaseList.Home ? ReleaseTests.Fixture("list") : ReleaseTests.Fixture("detail")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        for (var pass = 1; pass <= 3; pass++)
        {
            var task = await DispatchAsync("skip");
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            await engine.RunAsync(task, _ct);
            var oldState = await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=1");
            var pending = await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='pending'");
            var done = await ScalarAsync<long>("SELECT count(*) FROM data_detail");
            Assert.AreEqual("pending", oldState);
            Assert.AreEqual(1L, pending);
            Assert.AreEqual((long)pass, done);
            Assert.AreEqual(rule.DetailHost, await ScalarAsync<string>("SELECT extra->>'wait_host' FROM data_source WHERE id=1"));
            await ExecuteAsync("UPDATE sys_task SET status='abandoned' WHERE status='running'");
        }

        var recovery = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(recovery, _ct));
        using var capable = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri == ReleaseList.Home ? ReleaseTests.Fixture("list") : RuleTests.Sina("detail.html")),
        });
        using var capableClient = new HttpClient(capable);
        using var compatible = new HttpGateway(capableClient, TimeProvider.System,
            new CrawlDomains([ReleaseList.Home.Host, rule.DetailHost!]));
        await new RoundEngine(new ChannelBindings(_registry), compatible, _store).RunAsync(recovery, _ct);
        Assert.AreEqual(old.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail WHERE source_id=1"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE extra ? 'wait_host'"));
    }

    /// <summary>内容失败可在退避到期后重试，详情写入仍沿用原资源的适配器和模式。</summary>
    [TestMethod]
    public async Task InvalidDetailBacksOffAndLaterRecoversWithResourceSnapshot()
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var row = First();
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var resource = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(resource);
        await _store.FailAsync(task, resource, "页面结构无效", _ct);
        Assert.IsNull(await _store.TakeAsync(round, _ct));
        Assert.AreEqual("1", await ScalarAsync<string>("SELECT extra->>'fail_count' FROM data_source WHERE exec_status='failed'"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        await ExecuteAsync("""
            UPDATE channel SET write_mode='append',detail_adapter='future';
            UPDATE data_source SET extra=extra || jsonb_build_object('next_retry_at',now()-interval '1 second')
            """);
        var retry = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(retry);
        Assert.AreEqual("stats.zxfb.detail", retry.Detail);
        Assert.AreEqual("skip", retry.Mode);
        await _store.SaveDetailAsync(task, retry, row.Address, ReleaseTests.Fixture("detail"), _ct);
        Assert.AreEqual("{}", await ScalarAsync<string>("SELECT extra::text FROM data_source WHERE exec_status='success'"));
        Assert.AreEqual("skip", await ScalarAsync<string>("SELECT write_mode FROM data_detail"));
    }
}
