using System.Globalization;
using System.Threading.Channels;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Scheduler;
using Microsoft.Extensions.Logging;

namespace KSpider.Crawler.Hosting;

/// <summary>执行生命周期跟随宿主。连接丢失时保留在途任务，重连后仍能接收精确到代次的取消。</summary>
internal sealed partial class NodeJobs(CrawlerRegistration registration, RoundRepository repository,
    RoundEngine engine, ILogger<NodeJobs> logger, int maxConcurrentJobs = 4) : IDisposable
{
    // 等待名额的任务仍登记于 _active，接收流可以继续处理探测和取消。
    private readonly SemaphoreSlim _slots = maxConcurrentJobs is >= 1 and <= 128
        ? new(maxConcurrentJobs, maxConcurrentJobs)
        : throw new ArgumentOutOfRangeException(nameof(maxConcurrentJobs));

    /// <summary>宿主停止并等待任务退出后释放节点并发控制器。</summary>
    public void Dispose() => _slots.Dispose();

    private readonly Lock _gate = new();
    private readonly Dictionary<Dispatch, (CancellationTokenSource Stop, Task Work)> _active = [];

    internal int Count
    {
        get { lock (_gate) { return _active.Count; } }
    }

    internal bool Holds(string id)
    {
        lock (_gate)
        {
            return long.TryParse(id, CultureInfo.InvariantCulture, out var key) && _active.Keys.Any(d => d.Id == key);
        }
    }

    internal void Cancel(TaskCancel cancel)
    {
        if (!long.TryParse(cancel.TaskId, CultureInfo.InvariantCulture, out var id))
        {
            return;
        }
        lock (_gate)
        {
            if (_active.TryGetValue(new Dispatch(id, registration.NodeId, cancel.DispatchToken), out var job))
            {
                job.Stop.Cancel();
            }
        }
    }

    internal Task DrainAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_active.Values.Select(job => job.Work));
        }
    }

    internal void Start(TaskDispatch dispatch, ChannelWriter<NodeMessage> results, CancellationToken stopping)
    {
        if (!long.TryParse(dispatch.TaskId, CultureInfo.InvariantCulture, out var id) ||
            string.IsNullOrWhiteSpace(dispatch.DispatchToken))
        {
            return;
        }
        var task = new Dispatch(id, registration.NodeId, dispatch.DispatchToken);
        lock (_gate)
        {
            if (_active.ContainsKey(task))
            {
                return;
            }

            // 先登记再允许任务完成时移除，读取流不等待数据库或网络。
            var stop = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            var work = ExecuteAsync(task, results, stop);
            _active.Add(task, (stop, work));
        }
    }

    private async Task ExecuteAsync(Dispatch task, ChannelWriter<NodeMessage> results, CancellationTokenSource stop)
    {
        // 先退出登记路径，避免同步完成时在加入字典前就移除了任务。
        await Task.Yield();
        var ct = stop.Token;
        var acquired = false;
        try
        {
            await _slots.WaitAsync(ct);
            acquired = true;
            if (!await repository.ClaimAsync(task, ct))
            {
                return;
            }

            string? error = null;
            try
            {
                await engine.RunAsync(task, ct);
            }
            catch (Exception ex) when (ex is not (DispatchLostException or OperationCanceledException))
            {
                error = RoundEngine.Describe(ex);
                // 任务报告仍只存公开摘要，双重故障的两侧类型只留在节点日志中。
                var types = ex.InnerException is FailureRecordingException failure
                    ? failure.ErrorTypes : ex.GetBaseException().GetType().Name;
                Failed(logger, task.Id, error, types);
            }

            if (await repository.FinishAsync(task, error, ct) == 1)
            {
                // 流已断开时由 admin 复核库内终态，不能因通知丢失重复抓取。
                results.TryWrite(new NodeMessage
                {
                    TaskResult = new TaskResult
                    {
                        TaskId = task.Id.ToString(CultureInfo.InvariantCulture),
                        DispatchToken = task.Token,
                        Status = error is null ? "success" : "run_failed",
                        DetailJson = "{}",
                    },
                });
            }
        }
        catch (Exception ex) when (ex is DispatchLostException || ex is OperationCanceledException && ct.IsCancellationRequested)
        {
            // 取消、重派、关机均放弃所有后续写入。
        }
        catch (Exception ex)
        {
            Failed(logger, task.Id, "任务状态更新失败，等待对账", ex.GetBaseException().GetType().Name);
        }
        finally
        {
            // 从活动集合移除前归还名额，避免停机 Drain 已结束时仍访问并发控制器。
            if (acquired)
            {
                _slots.Release();
            }
            lock (_gate)
            {
                _active.Remove(task);
            }
            stop.Dispose();
        }
    }

    [LoggerMessage(2, LogLevel.Warning, "任务 {Id} 未完成，{Reason}（{Type}）")]
    private static partial void Failed(ILogger logger, long id, string reason, string type);
}
