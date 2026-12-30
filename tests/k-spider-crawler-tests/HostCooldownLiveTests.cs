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
    /// <summary>新浪列表和详情不同域名，详情站要求冷却，模拟后续同进程执行和替换进程。</summary>
    [TestMethod]
    public async Task SharedCooldownDoesNotChargeUnsentDetails()
    {
        var rule = RuleTests.Mixed with { BatchLimit = 1, DiscoveryLimit = 10000 };
        var snapshot = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip", rule);
        var calls = 0;
        DateTime? until = null;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var url = request.RequestUri!;
            if (url.Host == rule.Page(1).Host)
            {
                var list = url == rule.Page(1) ? "roll_page1.json" : "roll_page2.json";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina(list)) };
            }
            calls++;
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(20)) },
            };
        });
        using var client = new HttpClient(handler);
        var domains = new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]);
        using var a = new HttpGateway(client, TimeProvider.System, domains);
        using var b = new HttpGateway(client, TimeProvider.System, domains);
        foreach (var gateway in new[] { a, a, b })
        {
            var task = await DispatchAsync("skip");
            await using var command = new NpgsqlCommand("""
                UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
                WHERE id=@id
                """, _db);
            command.Parameters.AddWithValue("id", task.Id);
            command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
            await command.ExecuteNonQueryAsync(_ct);
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            var engine = new RoundEngine(new ChannelBindings(_registry), gateway, new RoundRepository(_connectionString));
            var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(1, await _store.FinishAsync(task, RoundEngine.Describe(error), _ct));
            await ExecuteAsync("UPDATE sys_task SET status='abandoned' WHERE status='run_failed'");
            var failed = await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='failed' AND extra->>'fail_count'='1'");
            Assert.AreEqual(1L, failed);
            Assert.AreEqual(1, calls);
            var current = await ScalarAsync<DateTime>("SELECT cooldown_until FROM sys_host_cooldown WHERE last_error IS NOT NULL");
            if (until is not null)
            {
                Assert.AreEqual(until, current);
                StringAssert.Contains(RoundEngine.Describe(error), "冷却中");
            }
            until = current;
            Assert.IsTrue(await ScalarAsync<bool>("SELECT cooldown_until>now()+interval '19 minutes' FROM sys_host_cooldown WHERE last_error IS NOT NULL"));
            Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='running'"));
        }
        await ExecuteAsync("UPDATE sys_host_cooldown SET cooldown_until=now()-interval '1 second' WHERE last_error IS NOT NULL");
        var token = await _store.AcquireHostAsync(rule.DetailHost!, _ct);
        await _store.ReleaseHostAsync(rule.DetailHost!, token, null, null, null);
    }

    /// <summary>并发持有者互斥，超时旧令牌不能释放新许可，绝对日期按数据库时钟判断。</summary>
    [TestMethod]
    public async Task HostPermitFencesOldOwnersAndFailsClosed()
    {
        var task = await DispatchAsync("skip", "running");
        var host = ReleaseList.Home.Host;
        var stale = await _store.AcquireHostAsync(host, _ct);
        await ExecuteAsync("UPDATE sys_host_cooldown SET lease_until=now()-interval '1 second'");
        var expired = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => _store.AcquireHostAsync(host, _ct));
        Assert.IsTrue(SourceFailure.WasDeferred(expired));
        // 只模拟管理员核对后的结果。恢复编号和时间保护由控制台集成测试验证。
        await ExecuteAsync("UPDATE sys_host_cooldown SET lease_token=NULL,lease_until=NULL WHERE lease_until<=now()");
        var current = await _store.AcquireHostAsync(host, _ct);
        await Assert.ThrowsExactlyAsync<KDbException>(() => _store.ReleaseHostAsync(host, stale, null, null, null));
        Assert.AreEqual(current, await ScalarAsync<Guid>("SELECT lease_token FROM sys_host_cooldown"));
        var calls = 0;
        using var handler = new ReleaseTests.ResponseHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var replacement = new RoundRepository(_connectionString);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var pending = gateway.GetAsync(ReleaseList.Home, replacement, task, deadline.Token);
        await Task.Delay(300, deadline.Token);
        Assert.IsFalse(pending.IsCompleted);
        var date = new DateTimeOffset(await ScalarAsync<DateTime>("SELECT now()+interval '1 hour'"));
        await _store.ReleaseHostAsync(host, current, "来源响应 HTTP 429", null, date);
        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => pending);
        Assert.IsTrue(SourceFailure.WasDeferred(failure));
        Assert.AreEqual(date.UtcDateTime, await ScalarAsync<DateTime>("SELECT cooldown_until FROM sys_host_cooldown"));
        await ExecuteAsync("ALTER TABLE sys_host_cooldown RENAME TO unavailable");
        await Assert.ThrowsExactlyAsync<KDbException>(() => gateway.GetAsync(ReleaseList.Home, replacement, task, deadline.Token));
        Assert.AreEqual(0, calls);
    }

    /// <summary>单篇缺失只影响本条，站点限流则应保留后续条目的待办状态。</summary>
    [TestMethod]
    [DataRow(HttpStatusCode.NotFound, 3, "success")]
    [DataRow(HttpStatusCode.TooManyRequests, 2, "pending")]
    public async Task MissingArticleAllowsNextItemButHostCooldownStopsBatch(
        HttpStatusCode firstStatus, int requests, string otherStatus)
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"batch_limit":2}'""");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var first = First();
        // 将有真实详情夹具的稿件排到第二位，第一位模拟单篇缺失或主机限流。
        var original = ReleaseTests.Fixture("list");
        var other = new ReleaseParser().ReadList(original)[1];
        var page = System.Text.Encoding.UTF8.GetString(original)
            .Replace(System.Text.Encoding.UTF8.GetString(first.Raw), string.Empty, StringComparison.Ordinal)
            .Replace(System.Text.Encoding.UTF8.GetString(other.Raw),
                System.Text.Encoding.UTF8.GetString(other.Raw) + System.Text.Encoding.UTF8.GetString(first.Raw),
                StringComparison.Ordinal);
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            if (request.RequestUri == other.Address)
            {
                return new HttpResponseMessage(firstStatus);
            }
            var body = request.RequestUri == ReleaseList.Home
                ? System.Text.Encoding.UTF8.GetBytes(page) : ReleaseTests.Fixture("detail");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        if (firstStatus == HttpStatusCode.NotFound)
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(first.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        }
        else
        {
            await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        }
        Assert.AreEqual(requests, handler.Calls);
        Assert.AreEqual("failed", await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=1"));
        Assert.AreEqual(otherStatus, await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=2"));
    }
}
