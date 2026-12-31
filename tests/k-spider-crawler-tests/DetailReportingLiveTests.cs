using System.Net;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>只拒绝领取后的状态回写。用不同 SQLSTATE 区分计罚、原位归还和等待能力。</summary>
    private Task RejectDetailReportAsync() => ExecuteAsync("""
        CREATE FUNCTION reject_detail_report() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION USING ERRCODE=CASE
                WHEN NEW.exec_status='failed' THEN '22012'
                WHEN NEW.extra ? 'wait_host' THEN '22013'
                ELSE '22014' END, MESSAGE='详情登记正文不可输出';
        END $$;
        CREATE TRIGGER reject_detail_report BEFORE UPDATE ON data_source
          FOR EACH ROW WHEN (OLD.id=1 AND OLD.exec_status='running' AND NEW.exec_status IN ('pending','failed'))
          EXECUTE FUNCTION reject_detail_report()
        """);

    /// <summary>首因与入库失败各自可追溯。缺适配器走正常分支，不能凭空制造第二个异常。</summary>
    [TestMethod]
    [DataRow("http", "22012")]
    [DataRow("parse", "22012")]
    [DataRow("cooldown", "22014")]
    [DataRow("host", "22013")]
    [DataRow("adapter", "22013")]
    public async Task DetailFailureSurvivesRejectedReport(string scenario, string state)
    {
        var old = (await SeedBackfillAsync(1)).Single().Address;
        await ExecuteAsync("""
            UPDATE data_source SET extra=extra || '{"fail_count":2}', retry_queued_at=now()-interval '1 hour'
            """);
        var queued = await ScalarAsync<DateTime>("SELECT retry_queued_at FROM data_source");
        if (scenario == "cooldown")
        {
            var token = await _store.AcquireHostAsync(old.Host, _ct);
            await _store.ReleaseHostAsync(old.Host, token, "来源响应 HTTP 429", TimeSpan.FromHours(1), null);
        }
        if (scenario == "adapter")
        {
            await ExecuteAsync("UPDATE data_source SET detail_adapter='missing.detail'");
        }
        await RejectDetailReportAsync();
        var task = await DispatchAsync("skip", "running");
        var requests = new List<Uri>();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            if (uri == old && scenario == "http")
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            // 给详情解析器一份列表响应，HTTP 成功但没有约定的正文。
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ReleaseTests.Fixture("list")) };
        });
        using var client = new HttpClient(handler);
        var hosts = new List<string> { ReleaseList.Home.Host };
        if (scenario != "host")
        {
            hosts.Add(old.Host);
        }
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains(hosts));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);

        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => engine.RunAsync(task, _ct));
        var expected = new List<Uri> { ReleaseList.Home };
        if (scenario is "http" or "parse")
        {
            expected.Add(old);
        }
        CollectionAssert.AreEqual(expected, requests);
        Assert.AreEqual("数据库操作失败", RoundEngine.Describe(error));
        Assert.AreEqual(queued, await ScalarAsync<DateTime>("""
            SELECT retry_queued_at FROM data_source WHERE id=1 AND exec_status='running'
              AND extra->>'fail_count'='2' AND NOT extra ?| ARRAY['next_retry_at','wait_host','last_error']
            """));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_detail_fault"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT NOT extra ?| ARRAY['added','updated'] FROM sys_task WHERE status='running'"));
        AssertDetailDiagnostics(scenario, state, error);
    }

    /// <summary>登记回滚不代表原始请求发生了事务回滚。网关等待和已发送的 HTTP 失败也要能区分。</summary>
    private static void AssertDetailDiagnostics(string scenario, string state, KDbException error)
    {
        if (scenario == "adapter")
        {
            Assert.IsTrue(error.RolledBack);
            Assert.AreEqual(state, Assert.IsInstanceOfType<PostgresException>(error.InnerException).SqlState);
            return;
        }
        var failure = Assert.IsInstanceOfType<FailureRecordingException>(error.InnerException);
        var report = Assert.IsInstanceOfType<KDbException>(failure.RecordingError);
        Assert.IsFalse(error.RolledBack);
        Assert.IsTrue(report.RolledBack);
        var rejected = Assert.IsInstanceOfType<PostgresException>(report.GetBaseException());
        Assert.AreEqual(state, rejected.SqlState);
        switch (scenario)
        {
            case "http":
                Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Assert.IsInstanceOfType<HttpRequestException>(failure.InnerException).StatusCode);
                break;
            case "cooldown":
                Assert.IsTrue(SourceFailure.WasDeferred(Assert.IsInstanceOfType<HttpRequestException>(failure.InnerException)));
                break;
            case "host":
                Assert.IsInstanceOfType<MissingHostException>(failure.InnerException);
                break;
            default:
                Assert.IsInstanceOfType<InvalidDataException>(failure.InnerException);
                break;
        }
        Assert.DoesNotContain(rejected.MessageText, error.ToString());
        Assert.DoesNotContain(failure.InnerException!.Message, error.ToString());
    }

    /// <summary>真实任务收尾仅保存数据库摘要。节点日志不得包含请求参数、响应原文或驱动报错正文。</summary>
    [TestMethod]
    public async Task DetailReportLogsOnlyBothErrorTypes()
    {
        var old = (await SeedBackfillAsync(1)).Single().Address;
        await RejectDetailReportAsync();
        var task = await DispatchAsync("skip");
        using var handler = new ReleaseTests.ResponseHandler(request => request.RequestUri == old
            ? throw new HttpRequestException("https://example.invalid/?key=敏感参数 正文片段")
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(ReleaseTests.Fixture("list")) });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host, old.Host]));
        var (message, result) = await CaptureFailedJobAsync(task, gateway);

        Assert.AreEqual(2, handler.Calls);
        Assert.AreEqual("run_failed", result.TaskResult.Status);
        Assert.AreEqual(task.Token, result.TaskResult.DispatchToken);
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT extra->>'last_error'='数据库操作失败' FROM sys_task WHERE status='run_failed'
            """));
        StringAssert.Contains(message, nameof(HttpRequestException));
        StringAssert.Contains(message, nameof(PostgresException));
        Assert.DoesNotContain("敏感参数", message);
        Assert.DoesNotContain("正文片段", message);
        Assert.DoesNotContain("详情登记正文不可输出", message);
    }

    /// <summary>请求发出后才允许测试持有任务锁，避免挡住列表提交或详情领取。</summary>
    private sealed class PausedDetailRequest : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Respond { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri == ReleaseList.Home)
            {
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(ReleaseTests.Fixture("list")) };
            }
            Started.SetResult();
            await Respond.Task.WaitAsync(cancellationToken);
            return new(HttpStatusCode.ServiceUnavailable);
        }
    }

    /// <summary>明确等到失败登记被任务行锁阻塞。取消和失去派发权不属于第二个存储故障。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BlockedDetailReportHonorsCancellationAndOwnership(bool cancel)
    {
        var task = await DispatchAsync("skip", "running");
        using var handler = new PausedDetailRequest();
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var run = engine.RunAsync(task, stop.Token);
        await handler.Started.Task.WaitAsync(timeout.Token);
        await using var block = await _db.BeginTransactionAsync(timeout.Token);
        await ExecuteAsync("SELECT id FROM sys_task FOR UPDATE");
        handler.Respond.SetResult();
        await InterruptBlockedReportAsync(run, block, stop, cancel, timeout.Token);
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT exec_status='running' AND retry_queued_at IS NULL AND NOT extra ?| ARRAY['fail_count','last_error']
            FROM data_source WHERE id=1
            """));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
    }
}
