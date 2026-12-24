using System.Net;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>JSON 列表和宽 HTML 详情分别遇到限制页时，下一节点须在发出请求之前观察到冷却。</summary>
    [TestMethod]
    [DataRow("acw_sc_v2")]
    [DataRow("aliyun_waf_captcha")]
    [DataRow("cloudflare_challenge")]
    [DataRow("image_captcha")]
    [DataRow("jsl_clearance")]
    [DataRow("slider_aliyun")]
    [DataRow("slider_geetest")]
    [DataRow("sms_captcha")]
    public Task RestrictionPrecedesFormatAndWrite(string kind) => CheckRestrictionAsync(kind, false);

    /// <summary>列表和详情共用的验证页还要遵守比默认冷却更长的等待要求。</summary>
    [TestMethod]
    public Task RestrictionPreservesLongWait() => CheckRestrictionAsync("slider_geetest", true);

    private async Task CheckRestrictionAsync(string kind, bool longWait)
    {
        var rule = RuleTests.Mixed with { MaxPages = 1, BatchLimit = 1, DetailPath = "body" };
        var denied = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"verify_{kind}.html"), _ct);
        foreach (var atList in new[] { true, false })
        {
            var requests = 0;
            using var handler = new ReleaseTests.ResponseHandler(request =>
            {
                if (!atList && request.RequestUri == rule.Page(1))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina("roll_page1.json")) };
                }
                requests++;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Headers = { RetryAfter = longWait ? new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(20)) : null },
                    Content = new ByteArrayContent(denied),
                };
            });
            using var client = new HttpClient(handler);
            for (var pass = 0; pass < 2; pass++)
            {
                var task = await ClaimMixedAsync(rule);
                using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]));
                var engine = new RoundEngine(new ChannelBindings(_registry), gateway, new RoundRepository(_connectionString));
                var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
                Assert.AreEqual(pass > 0, SourceFailure.WasDeferred(error));
                StringAssert.Contains(RoundEngine.Describe(error), "访问限制");
                Assert.AreEqual(1, requests);
                Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM sys_host_cooldown WHERE cooldown_until>now()"));
                Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
                Assert.AreEqual(atList ? 0L : 1L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE extra->>'fail_count'='1'"));
                if (longWait)
                {
                    Assert.AreEqual(1L, await ScalarAsync<long>(
                        "SELECT count(*) FROM sys_host_cooldown WHERE cooldown_until>now()+interval '19 minutes'"));
                }
                await _store.FinishAsync(task, RoundEngine.Describe(error), _ct);
            }
            await ExecuteAsync("TRUNCATE sys_host_cooldown");
        }
    }

    /// <summary>非法日期只隔离该条，修复前不改写历史字段，恢复后按原队列顺序领取。</summary>
    [TestMethod]
    public async Task InvalidRetryDoesNotBlockFollowingSource()
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = (await _store.LoadAsync(task, _ct)) with { Limit = 3 };
        var list = new ReleaseParser().ReadList(ReleaseTests.Fixture("list"));
        Assert.AreEqual(3, await _store.SaveListAsync(round, "stats.zxfb", list, _ct));
        await ExecuteAsync("""
            UPDATE data_source SET exec_status='failed',extra='{"next_retry_at":"2026-13-88T12:30:00Z","fail_count":3}' WHERE id=1
            """);
        var queued = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1");
        var healthy = await _store.TakeAsync(round, _ct);
        Assert.AreEqual(2L, healthy?.Id);
        Assert.AreEqual("2026-13-88T12:30:00Z", await ScalarAsync<string>("SELECT extra->>'next_retry_at' FROM data_source WHERE id=1"));
        await ExecuteAsync("""
            UPDATE data_source SET extra=extra||'{"next_retry_at":"2026-02-30T12:00:00+08:00"}' WHERE id=1
            """);
        Assert.AreEqual(2L, (await _store.TakeAsync(round, _ct))?.Id);
        await ExecuteAsync("""
            UPDATE data_source SET extra=extra||'{"next_retry_at":"2001-02-28T12:00:00Z"}' WHERE id=1
            """);
        Assert.AreEqual(1L, (await _store.TakeAsync(round, _ct))?.Id);
        Assert.AreEqual(queued, await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=1"));
        Assert.AreEqual("3", await ScalarAsync<string>("SELECT extra->>'fail_count' FROM data_source WHERE id=1"));
    }

    /// <summary>内置列表共用同一入口。普通网页作为 JSON 解析失败，不能给来源追加冷却。</summary>
    [TestMethod]
    public async Task NativeRestrictionAndOrdinaryFormatError()
    {
        var rule = RuleTests.Mixed with { MaxPages = 1 };
        var denied = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "verify_slider_geetest.html"), _ct);
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri == rule.Page(1) ? RuleTests.Sina("detail.html") : denied),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, "www.stats.gov.cn"]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var mixed = await ClaimMixedAsync(rule);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => engine.RunAsync(mixed, _ct));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_host_cooldown WHERE cooldown_until>now()"));
        await _store.FinishAsync(mixed, "普通格式错误", _ct);
        var native = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(native, _ct));
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(native, _ct));
        StringAssert.Contains(RoundEngine.Describe(error), "访问限制");
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM sys_host_cooldown WHERE cooldown_until>now()"));
    }
}
