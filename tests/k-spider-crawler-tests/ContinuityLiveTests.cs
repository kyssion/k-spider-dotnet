using System.Net;
using System.Text.Json;
using KSpider.Crawler.Adapter;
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
    /// <summary>把登记的跨站规则写入任务快照，确保替换节点时使用同一份执行参数。</summary>
    private async Task<Dispatch> ClaimMixedAsync(CrawlRule rule)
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
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        return task;
    }

    /// <summary>限流响应的正文超过成功载荷上限时，仍必须使用响应头中的等待秒数。</summary>
    [TestMethod]
    public async Task OversizedRateLimitPreservesHeadersAcrossNodes()
    {
        var task = await DispatchAsync("skip", "running");
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(20)) },
            Content = new ByteArrayContent(new byte[8 * 1024 * 1024 + 1]),
        });
        using var client = new HttpClient(handler) { MaxResponseContentBufferSize = 8 * 1024 * 1024 };
        using var first = new HttpGateway(client, TimeProvider.System);
        using var second = new HttpGateway(client, TimeProvider.System);
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => first.GetAsync(ReleaseList.Home, _store, task, _ct));
        Assert.AreEqual(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.IsTrue(await ScalarAsync<bool>("SELECT cooldown_until>now()+interval '19 minutes' FROM sys_host_cooldown"));
        var waiting = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            second.GetAsync(ReleaseList.Home, new RoundRepository(_connectionString), task, _ct));
        Assert.IsTrue(SourceFailure.WasDeferred(waiting));
        Assert.AreEqual(1, handler.Calls);
    }

    /// <summary>收到验证页的第一次请求已发送，后续独立网关只能观察冷却，不能再次访问或计罚。</summary>
    [TestMethod]
    public async Task ChallengePublishesCooldownBeforeNextNode()
    {
        var rule = RuleTests.Mixed with { BatchLimit = 1, DiscoveryLimit = 10, MaxPages = 1 };
        var denied = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "verify_image_captcha.html"), _ct);
        var details = 0;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var list = request.RequestUri == rule.Page(1);
            if (!list)
            {
                details++;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(list ? RuleTests.Sina("roll_page1.json") : denied),
            };
        });
        using var client = new HttpClient(handler);
        for (var pass = 0; pass < 3; pass++)
        {
            var task = await ClaimMixedAsync(rule);
            using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]));
            var engine = new RoundEngine(new ChannelBindings(_registry), gateway, new RoundRepository(_connectionString));
            var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(pass != 0, SourceFailure.WasDeferred(error));
            StringAssert.Contains(RoundEngine.Describe(error), "访问限制");
            Assert.AreEqual(1, details);
            Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM sys_host_cooldown WHERE cooldown_until>now()"));
            Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
            Assert.AreEqual(1, await ScalarAsync<int>("SELECT sum(coalesce((extra->>'fail_count')::int,0))::int FROM data_source"));
            await ExecuteAsync("UPDATE sys_task SET status='abandoned' WHERE status='running'");
        }
    }

    /// <summary>冷却主机拥有的历史条目超过额外扫描预算，仍能推进新站点；到期后先补最早一条。</summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(40)]
    public async Task ColdHistoryYieldsWithoutLosingPosition(int oldCount)
    {
        var rule = RuleTests.Mixed with { DiscoveryLimit = 100 };
        var first = await ClaimMixedAsync(rule);
        var round = await _store.LoadAsync(first, _ct);
        var old = new JsonRuleParser().Read(RuleTests.Sina("roll_page2.json"), rule, rule.Page(2)).Take(oldCount).ToList();
        Assert.AreEqual(oldCount, await _store.SaveListAsync(round, "web", old, _ct));
        var queued = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1");
        await ExecuteAsync("UPDATE sys_task SET status='abandoned'");
        var host = old[0].Address.Host;
        var token = await _store.AcquireHostAsync(host, _ct);
        await _store.ReleaseHostAsync(host, token, "来源响应 HTTP 429", TimeSpan.FromHours(1), null);
        var historical = 0;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var address = request.RequestUri!;
            if (address.Host == host)
            {
                historical++;
            }
            var raw = address.Host == host ? RuleTests.Sina("detail.html") : ReleaseTests.Fixture(address == ReleaseList.Home ? "list" : "detail");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host, host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        for (var pass = 1; pass <= 3; pass++)
        {
            var task = await DispatchAsync("skip");
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            var wait = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
            Assert.IsTrue(SourceFailure.WasDeferred(wait));
            Assert.AreEqual(0, historical);
            Assert.AreEqual((long)pass, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
            Assert.AreEqual(queued, await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1"));
            Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE extra ? 'fail_count' OR exec_status='running'"));
            await ExecuteAsync("UPDATE sys_task SET status='abandoned' WHERE status='running'");
        }
        await ExecuteAsync("UPDATE sys_host_cooldown SET cooldown_until=now()-interval '1 second' WHERE last_error IS NOT NULL");
        var resumed = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(resumed, _ct));
        await engine.RunAsync(resumed, _ct);
        Assert.AreEqual(1, historical);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_detail WHERE source_id=1"));
    }

    /// <summary>当前内置列表已冷却，也要让换源前的异域详情取得名额。该轮仍须报告列表不可用。</summary>
    [TestMethod]
    public async Task ColdNativeListStillAllowsHistoricalHost()
    {
        var rule = RuleTests.Mixed;
        var first = await ClaimMixedAsync(rule);
        var old = new JsonRuleParser().Read(RuleTests.Sina("roll_page1.json"), rule, rule.Page(1)).First();
        Assert.AreEqual(1, await _store.SaveListAsync(await _store.LoadAsync(first, _ct), "web", [old], _ct));
        await ExecuteAsync("UPDATE sys_task SET status='abandoned'");
        var host = ReleaseList.Home.Host;
        var token = await _store.AcquireHostAsync(host, _ct);
        await _store.ReleaseHostAsync(host, token, "来源响应 HTTP 429", TimeSpan.FromHours(1), null);
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            Assert.AreEqual(old.Address, request.RequestUri);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina("detail.html")) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([host, old.Address.Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var wait = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
        Assert.IsTrue(SourceFailure.WasDeferred(wait));
        Assert.AreEqual(1, handler.Calls);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_detail WHERE source_id=1"));
    }

    /// <summary>构造首屏解析失败与提交阶段异常。未确认回滚时不得给出确定的失败页。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task FirstPageParseAndCommitErrorsAreDistinguishable(bool duringCommit)
    {
        var rule = RuleTests.Mixed with { MaxPages = 1, DiscoveryLimit = 1 };
        var task = await ClaimMixedAsync(rule);
        if (duringCommit)
        {
            // 延迟触发器保证批量写入和统计均已执行，直到提交时才返回异常。
            await ExecuteAsync("""
                CREATE FUNCTION reject_commit() RETURNS trigger LANGUAGE plpgsql AS $$
                    BEGIN RAISE EXCEPTION '拒绝提交'; END $$;
                CREATE CONSTRAINT TRIGGER delayed AFTER INSERT ON data_source DEFERRABLE INITIALLY DEFERRED
                    FOR EACH ROW EXECUTE FUNCTION reject_commit();
                """);
        }
        var raw = RuleTests.Sina(duringCommit ? "roll_page1.json" : "detail.html");
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(raw),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        if (duringCommit)
        {
            var error = await Assert.ThrowsExactlyAsync<KDbException>(() => engine.RunAsync(task, _ct));
            Assert.IsFalse(error.RolledBack);
            Assert.AreEqual("P0001", (error.GetBaseException() as PostgresException)?.SqlState);
            Assert.IsTrue(await ScalarAsync<bool>("""
                SELECT extra @> '{"completed_pages":0,"list_complete":false,"list_stop_reason":"unknown"}'
                    AND NOT (extra ? 'failed_page') FROM sys_task
                """));
        }
        else
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => engine.RunAsync(task, _ct));
            Assert.IsTrue(await ScalarAsync<bool>("""
                SELECT extra @> '{"completed_pages":0,"failed_page":1,"list_complete":false,"list_stop_reason":"parse_error"}'
                FROM sys_task
                """));
        }
        Assert.AreEqual(1, handler.Calls);
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
    }

    /// <summary>扫描上限不代表列表已扫完，迟到的故障诊断也不能覆盖已提交的页。</summary>
    [TestMethod]
    public async Task CommittedScanBoundarySurvivesLateDiagnostic()
    {
        var rule = RuleTests.Mixed with { DiscoveryLimit = 1 };
        var task = await ClaimMixedAsync(rule);
        var round = await _store.LoadAsync(task, _ct);
        var row = new JsonRuleParser().Read(RuleTests.Sina("roll_page1.json"), rule, rule.Page(1)).First();
        Assert.AreEqual(1, await _store.SaveListAsync(round, "web", [row], _ct, progress: new PageProgress(1, 1, true, true)));
        await _store.RecordFailedPageAsync(task, 1, _ct, "unknown");
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT extra @> '{"completed_pages":1,"list_complete":false,"list_stop_reason":"scan_limit","scan_capped":true,"listed":1}'
                AND NOT (extra ? 'failed_page') FROM sys_task
            """));
    }

    /// <summary>重复中间页不证明后续为空；第二页拒写可定位，不能抹掉前页或累计未提交的计数。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DuplicateMiddlePageAndRejectedWriteHaveDistinctReports(bool rejectSecond)
    {
        var rule = RuleTests.Mixed with { BatchLimit = 1, DiscoveryLimit = 10000, MaxPages = 3 };
        var task = await ClaimMixedAsync(rule);
        var page = RuleTests.Sina("roll_page1.json");
        var next = RuleTests.Sina("roll_page2.json");
        var parser = new JsonRuleParser();
        var first = parser.Read(page, rule, rule.Page(1)).Select(x => x.Address).ToHashSet();
        var unseen = parser.Read(next, rule, rule.Page(3)).Select(x => x.Address).Except(first).Count();
        Assert.IsTrue(unseen > 0);
        if (rejectSecond)
        {
            await ExecuteAsync($"ALTER TABLE data_source ADD CONSTRAINT only_first CHECK (id<={first.Count})");
        }
        var requests = 0;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var url = request.RequestUri!;
            if (url.Host == rule.Page(1).Host)
            {
                requests++;
            }
            var raw = url.Host == rule.DetailHost ? RuleTests.Sina("detail.html") :
                url == rule.Page(3) || rejectSecond && url == rule.Page(2) ? next : page;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        if (rejectSecond)
        {
            await Assert.ThrowsExactlyAsync<KDbException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(2, requests);
            Assert.IsTrue(await ScalarAsync<bool>("""
                SELECT extra @> '{"completed_pages":1,"failed_page":2,"list_complete":false,"list_stop_reason":"write_error"}' FROM sys_task
                """));
        }
        else
        {
            await engine.RunAsync(task, _ct);
            Assert.AreEqual(3, requests);
            Assert.IsTrue(await ScalarAsync<bool>("""
                SELECT extra @> '{"completed_pages":3,"list_complete":true,"list_stop_reason":"completed"}'
                  AND NOT (extra ? 'failed_page') FROM sys_task
                """));
        }
        var saved = first.Count + (rejectSecond ? 0 : unseen);
        Assert.AreEqual(saved, await ScalarAsync<int>("SELECT count(*)::int FROM data_source"));
        Assert.AreEqual(saved, await ScalarAsync<int>("SELECT (extra->>'listed')::int FROM sys_task"));
        Assert.AreEqual(saved, await ScalarAsync<int>("SELECT (extra->>'unique_links')::int FROM sys_task"));
    }

    /// <summary>数据库拒绝冷却写入时，到期后仍只拦住该主机，其他节点不能再发请求。</summary>
    [TestMethod]
    public async Task UnconfirmedRateLimitRequiresReviewAfterExpiry()
    {
        var task = await DispatchAsync("skip", "running");
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(20)) },
        });
        using var client = new HttpClient(handler);
        using var first = new HttpGateway(client, TimeProvider.System);
        using var second = new HttpGateway(client, TimeProvider.System);
        await ExecuteAsync("ALTER TABLE sys_host_cooldown ADD CONSTRAINT refuse_wait CHECK (cooldown_until IS NULL)");
        await Assert.ThrowsExactlyAsync<KDbException>(() => first.GetAsync(ReleaseList.Home, _store, task, _ct));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT lease_until>now() AND cooldown_until IS NULL FROM sys_host_cooldown"));
        await ExecuteAsync("""
            ALTER TABLE sys_host_cooldown DROP CONSTRAINT refuse_wait;
            UPDATE sys_host_cooldown SET lease_until=now()-interval '1 second'
            """);
        var node = new RoundRepository(_connectionString);
        var waiting = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => second.GetAsync(ReleaseList.Home, node, task, _ct));
        Assert.IsTrue(SourceFailure.WasDeferred(waiting));
        StringAssert.Contains(waiting.Message, "核对");
        Assert.AreEqual(1, handler.Calls);
        var other = await node.AcquireHostAsync("other.example", _ct);
        await node.ReleaseHostAsync("other.example", other, null, null, null);
    }

    /// <summary>序列不随拒写回滚，能够核对补记上限以及同一许可应答丢失时的幂等性。</summary>
    [TestMethod]
    public async Task TransientReleaseRetriesPreserveConfirmedDeadline()
    {
        var host = ReleaseList.Home.Host;
        var token = await _store.AcquireHostAsync(host, _ct);
        await ExecuteAsync("""
            CREATE SEQUENCE release_attempt;
            CREATE FUNCTION reject_twice() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('release_attempt')<3 THEN RAISE EXCEPTION '模拟短暂拒写'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER retry_release BEFORE UPDATE ON sys_host_cooldown FOR EACH ROW EXECUTE FUNCTION reject_twice()
            """);
        Task Publish() => _store.ReleaseHostAsync(host, token, "来源响应 HTTP 429", TimeSpan.FromMinutes(20), null);
        await Publish();
        var deadline = await ScalarAsync<DateTime>("SELECT cooldown_until FROM sys_host_cooldown");
        Assert.IsTrue(await ScalarAsync<bool>("SELECT cooldown_until>now()+interval '19 minutes' AND lease_token IS NULL FROM sys_host_cooldown"));
        await Publish();
        Assert.AreEqual(deadline, await ScalarAsync<DateTime>("SELECT cooldown_until FROM sys_host_cooldown"));
        Assert.AreEqual(3L, await ScalarAsync<long>("SELECT last_value FROM release_attempt"));
    }

    /// <summary>内置单页列表即使一页未保存，也要给本次任务留下可追查的失败位置。</summary>
    [TestMethod]
    [DataRow("skip", "read_error")]
    [DataRow("skip", "parse_error")]
    [DataRow("overwrite", "read_error")]
    [DataRow("overwrite", "parse_error")]
    [DataRow("append", "read_error")]
    [DataRow("append", "parse_error")]
    public async Task NativeFirstPageFailureRecordsProgress(string mode, string reason)
    {
        var task = await DispatchAsync(mode);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        using var handler = new ReleaseTests.ResponseHandler(_ => reason == "read_error"
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ReleaseTests.Fixture("detail")) });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        Exception failure = reason == "read_error"
            ? await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct))
            : await Assert.ThrowsExactlyAsync<InvalidDataException>(() => engine.RunAsync(task, _ct));
        await _store.FinishAsync(task, RoundEngine.Describe(failure), _ct);
        Assert.AreEqual(reason, await ScalarAsync<string>("SELECT extra->>'list_stop_reason' FROM sys_task"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT status='run_failed' AND extra @> '{"failed_page":1,"completed_pages":0,"list_complete":false}' FROM sys_task
            """));
    }
}
