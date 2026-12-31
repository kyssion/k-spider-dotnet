using System.Globalization;
using System.Net;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Scheduler;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>真实节点收尾只上报存储失败，日志能区分两侧故障且不携带消息正文。</summary>
    [TestMethod]
    public async Task NodeReportsBothFailureTypesWithoutPayload()
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""
            ALTER TABLE sys_task ADD CONSTRAINT private_report CHECK (NOT extra ? 'failed_page')
            """);
        using var handler = new ReleaseTests.ResponseHandler(_ => throw new HttpRequestException("来源响应不可输出"));
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var log = new JobLog();
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        using var jobs = new NodeJobs(_node, _store, engine, log);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        var id = task.Id.ToString(CultureInfo.InvariantCulture);
        jobs.Start(new TaskDispatch { TaskId = id, DispatchToken = task.Token }, queue.Writer, _ct);
        await jobs.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10), _ct);

        var message = log.Messages.Single();
        StringAssert.Contains(message, nameof(HttpRequestException));
        StringAssert.Contains(message, nameof(PostgresException));
        Assert.DoesNotContain("来源响应不可输出", message);
        Assert.DoesNotContain("private_report", message);
        Assert.AreEqual(1, handler.Calls);
        Assert.IsTrue(queue.Reader.TryRead(out var result));
        Assert.AreEqual("run_failed", result.TaskResult.Status);
        Assert.AreEqual(task.Token, result.TaskResult.DispatchToken);
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT status='run_failed' AND extra->>'last_error'='数据库操作失败' AND NOT extra ? 'failed_page'
            FROM sys_task
            """));
    }

    private sealed class JobLog : ILogger<NodeJobs>
    {
        internal List<string> Messages { get; } = [];

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    /// <summary>让列表读取正常看到旧代，直到补记的条件更新等待行锁时才取消请求或提交换代。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task BlockedPageReportHonorsCancellationAndOwnership(bool cancel)
    {
        var task = await DispatchAsync("skip", "running");
        using var handler = new ReleaseTests.ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        await using var block = await _db.BeginTransactionAsync(timeout.Token);
        await ExecuteAsync("SELECT id FROM sys_task FOR UPDATE");
        var run = engine.RunAsync(task, stop.Token);
        await WaitForBlockedWriterAsync(timeout.Token);
        if (cancel)
        {
            await stop.CancelAsync();
            await Assert.ThrowsAsync<OperationCanceledException>(() => run);
            await block.RollbackAsync(timeout.Token);
        }
        else
        {
            await ExecuteAsync("""UPDATE sys_task SET extra='{"dispatch_token":"next"}'""");
            await block.CommitAsync(timeout.Token);
            await Assert.ThrowsExactlyAsync<DispatchLostException>(() => run);
        }
        Assert.AreEqual(1, handler.Calls);
        Assert.AreEqual(cancel ? "initial" : "next", await ScalarAsync<string>("SELECT extra->>'dispatch_token' FROM sys_task"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT status='running' AND NOT extra ?| ARRAY['failed_page','list_stop_reason'] FROM sys_task"));
    }

    /// <summary>仅拒绝预期的中断报告。独立事务回滚不能替第一页作废，也不能证明原页已回滚。</summary>
    [TestMethod]
    [DataRow("read_error")]
    [DataRow("parse_error")]
    [DataRow("write_error")]
    [DataRow("unknown")]
    public async Task PageFailureSurvivesRejectedReport(string reason)
    {
        var rule = RuleTests.Mixed with { BatchLimit = 1, DiscoveryLimit = 10000, MaxPages = 2 };
        var task = await ClaimMixedAsync(rule);
        await RejectPageReportAsync(reason);
        // 两页都有保存名额。确认第二页的写入确实有新键可用，避免把预算耗尽当成回滚成功。
        var parser = new JsonRuleParser();
        var first = parser.Read(RuleTests.Sina("roll_page1.json"), rule, rule.Page(1)).Select(row => row.Address).ToHashSet();
        Assert.IsTrue(parser.Read(RuleTests.Sina("roll_page2.json"), rule, rule.Page(2)).Any(row => !first.Contains(row.Address)));
        var requests = new List<Uri>();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var url = request.RequestUri!;
            requests.Add(url);
            if (url == rule.Page(2) && reason == "read_error")
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            var file = url == rule.Page(1) ? "roll_page1.json" : reason == "parse_error" ? "detail.html" : "roll_page2.json";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina(file)) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);

        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => engine.RunAsync(task, _ct));
        AssertPageDiagnostics(reason, error);
        CollectionAssert.AreEqual(new[] { rule.Page(1), rule.Page(2) }, requests);
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT extra @> '{"completed_pages":1,"list_complete":false}'
                AND NOT extra ? 'failed_page' AND extra->>'list_stop_reason' IS NULL FROM sys_task
            """));
        Assert.AreEqual(first.Count, await ScalarAsync<int>("SELECT (extra->>'listed')::int FROM sys_task"));
        Assert.AreEqual(first.Count, await ScalarAsync<int>("SELECT count(*)::int FROM data_source"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT bool_and(exec_status='pending' AND NOT extra ? 'fail_count') FROM data_source
            """));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
    }

    /// <summary>只对指定的报告原因注入二次故障，报告错分也会让断言失败。</summary>
    private async Task RejectPageReportAsync(string reason)
    {
        await ExecuteAsync($"""
            CREATE FUNCTION reject_report() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE SQLSTATE '22012' USING MESSAGE='补记内容不可输出'; END $$;
            CREATE TRIGGER reject_report BEFORE UPDATE ON sys_task FOR EACH ROW
                WHEN (NEW.extra->>'list_stop_reason'='{reason}') EXECUTE FUNCTION reject_report()
            """);
        if (reason is "write_error" or "unknown")
        {
            // 第二页的进度与资源同事务。用即时和延迟约束区分执行拒写与提交阶段故障。
            var timing = reason == "unknown" ? "DEFERRED" : "IMMEDIATE";
            await ExecuteAsync($"""
                CREATE FUNCTION reject_page() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE SQLSTATE '23514' USING MESSAGE='原页内容不可输出'; END $$;
                CREATE CONSTRAINT TRIGGER reject_page AFTER UPDATE ON sys_task DEFERRABLE INITIALLY {timing}
                    FOR EACH ROW WHEN (NEW.extra->>'completed_pages'='2') EXECUTE FUNCTION reject_page()
                """);
        }
    }

    /// <summary>首因决定原页回滚标志，补记事务始终独立拒写并回滚。</summary>
    private static void AssertPageDiagnostics(string reason, KDbException error)
    {
        var failure = Assert.IsInstanceOfType<FailureRecordingException>(error.InnerException);
        var report = Assert.IsInstanceOfType<KDbException>(failure.RecordingError);
        Assert.IsTrue(report.RolledBack);
        var rejected = Assert.IsInstanceOfType<PostgresException>(report.GetBaseException());
        Assert.AreEqual("22012", rejected.SqlState);
        Assert.AreEqual(reason == "write_error", error.RolledBack);
        if (reason == "read_error")
        {
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, Assert.IsInstanceOfType<HttpRequestException>(failure.InnerException).StatusCode);
        }
        else if (reason == "parse_error")
        {
            Assert.IsInstanceOfType<InvalidDataException>(failure.InnerException);
        }
        else
        {
            Assert.AreEqual(reason == "write_error", Assert.IsInstanceOfType<KDbException>(failure.InnerException).RolledBack);
            Assert.AreEqual("23514", Assert.IsInstanceOfType<PostgresException>(error.GetBaseException()).SqlState);
        }
        Assert.AreEqual("数据库操作失败", RoundEngine.Describe(error));
        Assert.DoesNotContain(rejected.MessageText, error.ToString());
        Assert.DoesNotContain(error.GetBaseException().Message, error.ToString());
    }
}
