using System.Globalization;
using System.Net;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Scheduler;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>排队时过期不再接单，执行时过期不允许新批次或迟到终态。</summary>
    [TestMethod]
    public async Task DeadlineGuardsClaimsWritesAndResults()
    {
        var task = await DispatchAsync("overwrite");
        await ExecuteAsync("""
            UPDATE sys_task SET create_time=now()-interval '2 minutes',
            task_detail=task_detail || '{"max_runtime_seconds":10}'::jsonb
            """);
        Assert.IsFalse(await _store.ClaimAsync(task, _ct));
        await ExecuteAsync("UPDATE sys_task SET status='running'");
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() => _store.TakeAsync(
            new ChannelRound(task, DateTime.UtcNow, 1, 1, "s", "d", "overwrite"), _ct));
        Assert.AreEqual(0, await _store.FinishAsync(task, null, _ct));
    }

    /// <summary>派发换代或取消后旧节点不能再写入，存储异常也不得计入内容重试。</summary>
    [TestMethod]
    public async Task StaleDispatchCannotCommitAndDatabaseErrorsLeaveDataRetriesUntouched()
    {
        var task = await DispatchAsync("skip");
        Assert.IsFalse(await _store.ClaimAsync(task with { Node = Guid.NewGuid() }, _ct));
        Assert.IsFalse(await _store.ClaimAsync(task with { Token = "old" }, _ct));
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        Assert.IsFalse(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var row = First();
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var resource = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(resource);
        var bytes = ReleaseTests.Fixture("detail");
        await Assert.ThrowsExactlyAsync<KDbException>(() =>
            _store.SaveDetailAsync(task, resource with { Id = long.MaxValue }, row.Address, bytes, _ct));
        Assert.AreEqual("{}", await ScalarAsync<string>("SELECT extra::text FROM data_source"));

        await ExecuteAsync("""UPDATE sys_task SET extra='{"dispatch_token":"next"}'""");
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() =>
            _store.SaveDetailAsync(task, resource, row.Address, bytes, _ct));
        Assert.AreEqual(0, await _store.FinishAsync(task, null, _ct));
        var next = task with { Token = "next" };
        var resumed = await _store.TakeAsync(round with { Dispatch = next }, _ct);
        Assert.AreEqual(resource.Id, resumed?.Id);
        await ExecuteAsync("UPDATE sys_task SET status='cancelled'");
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() =>
            _store.FailAsync(next, resource, "不应写入", _ct));
        Assert.AreEqual(0, await _store.FinishAsync(next, null, _ct));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual("{}", await ScalarAsync<string>("SELECT extra::text FROM data_source"));
    }

    /// <summary>通过已进入请求的信号控制取消时机，避免用固定延时猜测任务是否启动。</summary>
    private sealed class PendingRequest : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("请求只能由取消结束");
        }
    }

    /// <summary>没有 admin 取消帧时，节点仍在本轮到期后取消阻塞请求并释放执行名额。</summary>
    [TestMethod]
    public async Task DeadlineInterruptsRequestWithoutAdmin()
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"max_runtime_seconds":2}'::jsonb""");
        using var handler = new PendingRequest();
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        using var jobs = new NodeJobs(_node, _store, new RoundEngine(new ChannelBindings(_registry), gateway, _store),
            NullLogger<NodeJobs>.Instance, 1);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        jobs.Start(new TaskDispatch { TaskId = task.Id.ToString(CultureInfo.InvariantCulture), DispatchToken = task.Token },
            queue.Writer, stop.Token);
        await handler.Started.Task.WaitAsync(stop.Token);
        await jobs.DrainAsync().WaitAsync(stop.Token);
        Assert.AreEqual(0, jobs.Count);
        Assert.IsFalse(queue.Reader.TryRead(out _));
        Assert.AreEqual("running", await ScalarAsync<string>("SELECT status FROM sys_task"));
    }

    /// <summary>排队任务尚未写 running，取消它不会中断正占用名额的任务。</summary>
    [TestMethod]
    public async Task QueuedJobCanBeCancelledBeforeClaim()
    {
        var first = await DispatchAsync("skip");
        var second = await DispatchAsync("skip");
        using var handler = new PendingRequest();
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        using var jobs = new NodeJobs(_node, _store, new RoundEngine(new ChannelBindings(_registry), gateway, _store),
            NullLogger<NodeJobs>.Instance, 1);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var a = first.Id.ToString(CultureInfo.InvariantCulture);
        var b = second.Id.ToString(CultureInfo.InvariantCulture);
        jobs.Start(new TaskDispatch { TaskId = a, DispatchToken = first.Token }, queue.Writer, deadline.Token);
        await handler.Started.Task.WaitAsync(deadline.Token);
        jobs.Start(new TaskDispatch { TaskId = b, DispatchToken = second.Token }, queue.Writer, deadline.Token);
        Assert.IsTrue(jobs.Holds(b));
        await Task.Delay(100, deadline.Token);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM sys_task WHERE status='running'"));
        jobs.Cancel(new TaskCancel { TaskId = b, DispatchToken = second.Token });
        while (jobs.Holds(b))
        {
            await Task.Delay(10, deadline.Token);
        }
        Assert.IsTrue(jobs.Holds(a));
        jobs.Cancel(new TaskCancel { TaskId = a, DispatchToken = first.Token });
        await jobs.DrainAsync().WaitAsync(deadline.Token);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM sys_task WHERE status='pushed'"));
    }

    /// <summary>取消生效后释放执行名额，节点不得再用迟到的采集结果覆盖终态。</summary>
    [TestMethod]
    public async Task MatchingCancellationInterruptsRequestWithoutOverwritingTerminalState()
    {
        var task = await DispatchAsync("skip");
        using var handler = new PendingRequest();
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var jobs = new NodeJobs(_node, _store,
            new RoundEngine(new ChannelBindings(_registry), gateway, _store), NullLogger<NodeJobs>.Instance);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        var id = task.Id.ToString(CultureInfo.InvariantCulture);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        jobs.Start(new TaskDispatch { TaskId = id, DispatchToken = task.Token }, queue.Writer, stop.Token);
        await handler.Started.Task.WaitAsync(stop.Token);
        await ExecuteAsync("UPDATE sys_task SET status='cancelled'");
        jobs.Cancel(new TaskCancel { TaskId = id, DispatchToken = task.Token });
        await jobs.DrainAsync().WaitAsync(stop.Token);
        Assert.IsFalse(jobs.Holds(id));
        Assert.IsFalse(queue.Reader.TryRead(out _));
        Assert.AreEqual("cancelled", await ScalarAsync<string>("SELECT status FROM sys_task"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
    }

    /// <summary>派发先于推送确认时仍只能执行一次，回报结果必须与数据库终态一致。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task NodeHandlesDispatchRaceAndReportsDatabaseResult(bool valid)
    {
        var task = await DispatchAsync("skip", "pushing");
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ReleaseTests.Fixture(request.RequestUri == ReleaseList.Home || !valid ? "list" : "detail")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var jobs = new NodeJobs(_node, _store, engine, NullLogger<NodeJobs>.Instance);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        var dispatch = new TaskDispatch { TaskId = task.Id.ToString(CultureInfo.InvariantCulture), DispatchToken = task.Token };
        jobs.Start(dispatch, queue.Writer, _ct);
        jobs.Start(dispatch, queue.Writer, _ct);
        Assert.IsTrue(jobs.Holds(dispatch.TaskId));
        Assert.AreEqual(1, jobs.Count);
        jobs.Cancel(new TaskCancel { TaskId = dispatch.TaskId, DispatchToken = "stale" });
        await Task.Delay(150, _ct);
        await ExecuteAsync("UPDATE sys_task SET status='pushed'");
        await jobs.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10), _ct);
        Assert.AreEqual(0, jobs.Count);
        Assert.AreEqual(2, handler.Calls);
        Assert.IsTrue(queue.Reader.TryRead(out var message));
        Assert.AreEqual(task.Token, message?.TaskResult.DispatchToken);
        Assert.AreEqual(valid ? "success" : "run_failed", message?.TaskResult.Status);
        Assert.AreEqual(message?.TaskResult.Status, await ScalarAsync<string>("SELECT status FROM sys_task"));
        Assert.AreEqual(valid ? "success" : "failed", await ScalarAsync<string>("SELECT exec_status FROM data_source"));
        Assert.AreEqual(valid ? 1L : 0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
    }
}
