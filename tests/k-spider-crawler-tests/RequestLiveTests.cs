using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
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
    /// <summary>发送前已领到许可，但归属查询被锁阻塞。请求取消后仍要归还原许可，且不产生主机冷却。</summary>
    [TestMethod]
    public async Task CancelDuringOwnerCheckReturnsPermitWithoutSending()
    {
        var task = await DispatchAsync("skip", "running");
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ReleaseTests.Fixture("list")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var request = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await using var block = await _db.BeginTransactionAsync(timeout.Token);
        await ExecuteAsync("LOCK TABLE sys_task IN ACCESS EXCLUSIVE MODE");
        var pending = gateway.GetAsync(ReleaseList.Home, _store, task, request.Token);
        while (!await ScalarAsync<bool>("SELECT EXISTS(SELECT FROM pg_locks WHERE relation='sys_task'::regclass AND NOT granted)"))
        {
            await Task.Delay(10, timeout.Token);
        }
        var token = await ScalarAsync<Guid>("SELECT lease_token FROM sys_host_cooldown");
        await request.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending.WaitAsync(timeout.Token));
        Assert.AreEqual(0, handler.Calls);
        Assert.AreEqual(token, await ScalarAsync<Guid>("""
            SELECT released_token FROM sys_host_cooldown
            WHERE lease_token IS NULL AND lease_until IS NULL AND cooldown_until IS NULL AND last_error IS NULL
            """));
        await block.CommitAsync(timeout.Token);
        await gateway.GetAsync(ReleaseList.Home, _store, task, timeout.Token);
        Assert.AreEqual(1, handler.Calls);
    }

    /// <summary>在数据库发布冷却之前阻塞归还。第二次访问须排在本机互斥之后，随后读到已提交的共享冷却。</summary>
    [TestMethod]
    public async Task LocalWaiterCannotPassWhileCooldownIsPublishing()
    {
        var task = await DispatchAsync("skip", "running");
        await ExecuteAsync("""
            CREATE TABLE release_barrier(id int);
            CREATE FUNCTION wait_for_release() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM id FROM release_barrier;
                RETURN NEW;
            END $$;
            CREATE TRIGGER wait_for_release BEFORE UPDATE ON sys_host_cooldown
                FOR EACH ROW WHEN (NEW.cooldown_until IS NOT NULL) EXECUTE FUNCTION wait_for_release()
            """);
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ReleaseTests.Fixture("list")),
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(20)) },
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = timeout.Token;
        await using var block = await _db.BeginTransactionAsync(ct);
        await ExecuteAsync("LOCK TABLE release_barrier IN ACCESS EXCLUSIVE MODE");
        var first = gateway.GetAsync(ReleaseList.Home, _store, task, ct,
            inspect: _ => throw SourceFailure.Restricted("来源业务限制"));
        while (!await ScalarAsync<bool>("SELECT EXISTS(SELECT FROM pg_locks WHERE relation='release_barrier'::regclass AND NOT granted)"))
        {
            await Task.Delay(10, ct);
        }
        Assert.IsTrue(await ScalarAsync<bool>("SELECT lease_token IS NOT NULL AND cooldown_until IS NULL FROM sys_host_cooldown"));
        var second = gateway.GetAsync(ReleaseList.Home, _store, task, ct);
        Assert.IsFalse(second.IsCompleted);
        await block.CommitAsync(ct);
        var denied = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => first);
        Assert.IsFalse(SourceFailure.WasDeferred(denied));
        var waiting = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => second);
        Assert.IsTrue(SourceFailure.WasDeferred(waiting));
        StringAssert.Contains(waiting.Message, "来源业务限制");
        Assert.AreEqual(1, handler.Calls);
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT lease_token IS NULL AND last_error='来源业务限制' AND cooldown_until>now()+interval '19 minutes'
            FROM sys_host_cooldown
            """));
    }

    /// <summary>真实请求出口遇到两次归还拒写。补记必须沿用原令牌和限流期限，其他域名仍能正常请求。</summary>
    [TestMethod]
    public async Task ReleaseRetriesPublishCooldownWithoutResending()
    {
        var task = await DispatchAsync("skip", "running");
        await ExecuteAsync("""
            CREATE SEQUENCE releases;
            CREATE FUNCTION refuse_release() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF OLD.lease_token IS DISTINCT FROM NEW.released_token OR NEW.cooldown_until IS NULL THEN
                    RAISE EXCEPTION '释放不得丢失令牌或限流期限';
                END IF;
                IF nextval('releases') < 3 THEN RAISE EXCEPTION '模拟暂时拒写'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER refuse_release BEFORE UPDATE ON sys_host_cooldown
                FOR EACH ROW WHEN (OLD.lease_token IS NOT NULL AND NEW.last_error IS NOT NULL)
                EXECUTE FUNCTION refuse_release()
            """);
        var other = RuleTests.Mixed.Page(1);
        using var handler = new ReleaseTests.ResponseHandler(request => request.RequestUri == other
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina("roll_page1.json")) }
            : new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(20)) },
            });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host, other.Host]));
        var denied = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            gateway.GetAsync(ReleaseList.Home, _store, task, _ct));
        Assert.AreEqual(HttpStatusCode.TooManyRequests, denied.StatusCode);
        Assert.AreEqual(1, handler.Calls);
        Assert.AreEqual(3L, await ScalarAsync<long>("SELECT last_value FROM releases"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT lease_token IS NULL AND released_token IS NOT NULL AND cooldown_until > now()+interval '19 minutes'
            FROM sys_host_cooldown
            """));
        using var next = new HttpGateway(client, TimeProvider.System);
        var deferred = await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            next.GetAsync(ReleaseList.Home, _store, task, _ct));
        Assert.IsTrue(SourceFailure.WasDeferred(deferred));
        Assert.AreEqual(1, handler.Calls);
        await gateway.GetAsync(other, _store, task, _ct);
        Assert.AreEqual(2, handler.Calls);
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_host_cooldown WHERE lease_token IS NOT NULL"));
    }

    /// <summary>列表成功后详情解析域名失败，只冷却主机，资源仍可在原位置领取。</summary>
    [TestMethod]
    public async Task WrappedDnsFailurePreservesPendingResource()
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        using var handler = new ReleaseTests.ResponseHandler(request => request.RequestUri == ReleaseList.Home
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ReleaseTests.Fixture("list")) }
            : throw new HttpRequestException(HttpRequestError.ConnectionError, "连接失败",
                new SocketException((int)SocketError.HostNotFound)));
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
        Assert.AreEqual("来源 DNS 解析失败", RoundEngine.Describe(failure));
        Assert.AreEqual(2, handler.Calls);
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT exec_status='pending' AND retry_queued_at IS NULL
                AND NOT extra ? 'fail_count' AND NOT extra ? 'next_retry_at' FROM data_source
            """));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT cooldown_until>now() AND lease_token IS NULL FROM sys_host_cooldown"));
    }

    /// <summary>阻塞共享许可，模拟取消通知丢失、已重派或排队期间到期。先确认另一连接已经提交再解除等待。</summary>
    [TestMethod]
    [DataRow("cancelled")]
    [DataRow("reassigned")]
    [DataRow("expired")]
    public async Task LostOwnerNeverSendsAfterWaiting(string change)
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ReleaseTests.Fixture("list")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var block = await _db.BeginTransactionAsync(timeout.Token);
        await ExecuteAsync("LOCK TABLE sys_host_cooldown IN ACCESS EXCLUSIVE MODE");
        var run = engine.RunAsync(task, timeout.Token);
        while (true)
        {
            await ExecuteAsync("SELECT pg_stat_clear_snapshot()");
            if (await ScalarAsync<bool>("SELECT EXISTS(SELECT FROM pg_stat_activity WHERE pg_backend_pid()=ANY(pg_blocking_pids(pid)))"))
            {
                break;
            }
            await Task.Delay(10, timeout.Token);
        }
        await using var other = new NpgsqlConnection(_connectionString);
        await other.OpenAsync(timeout.Token);
        await using var update = new NpgsqlCommand(change switch
        {
            "cancelled" => "UPDATE sys_task SET status='cancelled'",
            "reassigned" => """UPDATE sys_task SET extra=extra||'{"dispatch_token":"new"}'""",
            _ => """UPDATE sys_task SET create_time=now()-interval '2 minutes',task_detail=task_detail||'{"max_runtime_seconds":60}'""",
        }, other);
        Assert.AreEqual(1, await update.ExecuteNonQueryAsync(timeout.Token));
        Assert.AreEqual(0, handler.Calls);
        await block.CommitAsync(timeout.Token);
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() => run);
        Assert.AreEqual(0, handler.Calls);
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT lease_token IS NULL AND cooldown_until IS NULL FROM sys_host_cooldown"));
    }

    /// <summary>第二次许可提交时取消，分别覆盖规则分页和跨主机详情。第一页可保留，后续不发送、不计错。</summary>
    [TestMethod]
    [DataRow(2)]
    [DataRow(1)]
    public async Task RecheckEveryPageAndDetail(int pages)
    {
        var rule = RuleTests.Mixed with { MaxPages = pages, BatchLimit = 1 };
        var task = await ClaimMixedAsync(rule);
        await ExecuteAsync("""
            CREATE SEQUENCE permits;
            CREATE FUNCTION cancel_second() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('permits')=2 THEN
                    UPDATE sys_task SET status='cancelled' WHERE status='running';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER second_request AFTER INSERT OR UPDATE ON sys_host_cooldown
                FOR EACH ROW WHEN (NEW.lease_token IS NOT NULL) EXECUTE FUNCTION cancel_second()
            """);
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            Assert.AreEqual(rule.Page(1), request.RequestUri);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina("roll_page1.json")) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() => engine.RunAsync(task, _ct));
        Assert.AreEqual(1, handler.Calls);
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT last_value FROM permits"));
        Assert.AreEqual("cancelled", await ScalarAsync<string>("SELECT status FROM sys_task"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT count(*)>0 AND bool_and(NOT (extra ? 'fail_count')) FROM data_source"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT bool_and(lease_token IS NULL AND cooldown_until IS NULL) FROM sys_host_cooldown"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
    }

    /// <summary>交替使用节点，避免本地缓存掩盖共享等待丢失。正常页面即使有相同的头也不产生冷却。</summary>
    [TestMethod]
    [DataRow(200, true)]
    [DataRow(200, false)]
    [DataRow(429, false)]
    public async Task DeniedResponseHonorsHeader(int status, bool date)
    {
        var task = await DispatchAsync("skip", "running");
        var denied = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "verify_slider_geetest.html"), _ct);
        var retry = date ? new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddMinutes(20))
            : new RetryConditionHeaderValue(TimeSpan.FromMinutes(20));
        var normal = true;
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(normal ? HttpStatusCode.OK : (HttpStatusCode)status)
        {
            Headers = { RetryAfter = retry },
            Content = new ByteArrayContent(normal ? ReleaseTests.Fixture("list") : denied),
        });
        using var client = new HttpClient(handler);
        using var first = new HttpGateway(client, TimeProvider.System);
        await first.GetAsync(ReleaseList.Home, _store, task, _ct);
        Assert.IsTrue(await ScalarAsync<bool>("SELECT cooldown_until IS NULL FROM sys_host_cooldown"));
        normal = false;
        using var second = new HttpGateway(client, TimeProvider.System);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => second.GetAsync(ReleaseList.Home, _store, task, _ct));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT cooldown_until BETWEEN now()+interval '19 minutes' AND now()+interval '21 minutes' FROM sys_host_cooldown"));
        await ExecuteAsync("UPDATE sys_host_cooldown SET cooldown_until=cooldown_until-interval '61 seconds'");
        using var third = new HttpGateway(client, TimeProvider.System);
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => third.GetAsync(ReleaseList.Home, _store, task, _ct));
        Assert.IsTrue(SourceFailure.WasDeferred(error));
        Assert.AreEqual(2, handler.Calls);
    }

    /// <summary>队首计数异常不占发送名额。请求已发出后计数损坏也不得回滚健康行。</summary>
    [TestMethod]
    public async Task InvalidFailureCountPreservesQueue()
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail||'{"batch_limit":2}'""");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var list = new ReleaseParser().ReadList(ReleaseTests.Fixture("list"));
        Assert.AreEqual(2, await _store.SaveListAsync(round, "stats.zxfb", list, _ct));
        var queued = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1");
        await ExecuteAsync("""UPDATE data_source SET extra='{"fail_count":"bad"}' WHERE id=1""");
        using var handler = new ReleaseTests.ResponseHandler(r =>
        {
            Assert.AreNotEqual(list[0].Address, r.RequestUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(ReleaseTests.Fixture(r.RequestUri == ReleaseList.Home ? "list" : "detail")),
            };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        await new RoundEngine(new ChannelBindings(_registry), gateway, _store).RunAsync(task, _ct);
        // 追新列表还会补入未见的新键，两个名额都应留给健康详情。
        Assert.AreEqual(3, handler.Calls);
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT count(*) FROM data_detail WHERE source_id<>1"));
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_detail WHERE source_id=2"));
        Assert.AreEqual("bad", await ScalarAsync<string>("SELECT extra->>'fail_count' FROM data_source WHERE id=1"));
        await ExecuteAsync("""UPDATE data_source SET extra='{"fail_count":"1"}' WHERE id=1""");
        var source = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(source);
        Assert.AreEqual(1L, source.Id);
        await ExecuteAsync("""UPDATE data_source SET extra='{"fail_count":2147483647}' WHERE id=1""");
        await _store.FailAsync(task, source, "测试", _ct);
        var next = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(next);
        Assert.AreNotEqual(source.Id, next.Id);
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE id=1 AND extra ? 'next_retry_at'"));
        Assert.AreEqual("2147483647", await ScalarAsync<string>("SELECT extra->>'fail_count' FROM data_source WHERE id=1"));
        Assert.AreEqual(queued, await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1"));
    }
}
