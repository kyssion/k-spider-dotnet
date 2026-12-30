using KSpider.Admin.Common.Json;
using KSpider.Admin.Common.Logging;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KSpider.Admin.Scheduler;

/// <summary>人工重试的派发结果，节点最终执行结果仍由任务查询提供。</summary>
public enum RetryOutcome
{
    /// <summary>已推送，或节点已接手本次执行。</summary>
    Dispatched,
    /// <summary>原任务不存在。</summary>
    NotFound,
    /// <summary>不允许人工介入的任务状态。</summary>
    NotFailed,
    /// <summary>当前执行引擎无法识别该任务包。</summary>
    InvalidTask,
    /// <summary>渠道暂停、退役或已不存在。</summary>
    Inactive,
    /// <summary>另一个任务占用渠道。</summary>
    Busy,
    /// <summary>没有可执行该快照的在线节点。</summary>
    Unavailable,
    /// <summary>其他操作已改变任务或渠道状态。</summary>
    Conflict,
    /// <summary>推送失败已写回，可以再次尝试。</summary>
    DispatchFailed,
}

/// <summary>换代未命中时将响应与互斥归属分开判断。Busy 还需区分渠道停用与容量不足。</summary>
internal readonly record struct RetryMiss(RetryOutcome Outcome, bool ReleaseGuard)
{
    /// <summary>依据数据库复读的同一任务判断。没读到状态与仓储确认任务不存在有不同的释放语义。</summary>
    internal static RetryMiss Decide(SysTaskRecord original, TaskTransitionResult result)
    {
        if (result.Outcome == TaskTransitionOutcome.NotFound)
        {
            return new(RetryOutcome.NotFound, true);
        }
        if (result.Outcome == TaskTransitionOutcome.Conflict && result.Task == original)
        {
            return new(RetryOutcome.Busy, false);
        }

        // 另一请求可能已经换代，甚至再次失败。只有明确的终态才能解除渠道占用。
        var terminal = result.Task is { } observed &&
            AdminTaskStatusExtensions.TryParse(observed.Status, out var state) && state.IsTerminal();
        return new(RetryOutcome.Conflict, terminal);
    }
}

/// <summary>手动重派与定时建单共享互斥和选点，不创建任务，也不推进渠道调度时间。</summary>
public sealed class TaskRetryService(
    IAdminTaskService tasks,
    IChannelRepository channels,
    ChannelRoundGuard guard,
    INodeDirectory directory,
    NodeSelector selector,
    INodeDispatcher dispatcher,
    IHostApplicationLifetime lifetime,
    ILogger<TaskRetryService> logger)
{
    /// <summary>只允许重试失败的渠道列表轮。任务快照和执行节点均由服务端决定。</summary>
    public async Task<RetryOutcome> RetryAsync(long id, CancellationToken ct)
    {
        var task = await tasks.GetAsync(id, ct);
        if (task is null)
        {
            return RetryOutcome.NotFound;
        }
        if (!TaskStateMachine.CanRetryManually(task.Status))
        {
            return RetryOutcome.NotFailed;
        }
        var detail = TaskDetail.ReadForDispatch(task.TaskDetailJson);
        if (task.TaskType != TaskTypes.ChannelRound || detail is null || task.NodeId == Guid.Empty ||
            TaskDetail.ReadDispatchIdentity(task.ExtraJson) is null)
        {
            return RetryOutcome.InvalidTask;
        }
        if ((await channels.GetAsync(detail.ChannelId, ct))?.Status != "active")
        {
            return RetryOutcome.Inactive;
        }

        // 原节点故障修复后可以再次接单。旧任务与自动对账共用无快照兼容路径。
        var candidates = directory.GetOnlineNodes(NodeTypes.Crawler);
        var node = selector.Select(candidates, detail.Execution);
        if (node is null)
        {
            return RetryOutcome.Unavailable;
        }
        ct.ThrowIfCancellationRequested();
        if (!guard.TryAcquire(detail.ChannelId, id))
        {
            return RetryOutcome.Busy;
        }

        // 失败任务原本即可持有互斥。取得占用后由数据库裁决，浏览器断开不能把任务遗留在 pushing。
        return await AssignAsync(task, detail, node, candidates, lifetime.ApplicationStopping);
    }

    /// <summary>选点预检之后仍需在库内复核容量。只有取得新代次的请求才能执行下行。</summary>
    private async Task<RetryOutcome> AssignAsync(SysTaskRecord task, TaskDetail detail, NodeSnapshot node,
        IReadOnlyList<NodeSnapshot> candidates, CancellationToken stopping)
    {
        var (target, result) = await selector.AssignRetryAsync(task, detail.Execution, node, candidates,
            candidate => tasks.TryManualRetryAsync(task, candidate, stopping));
        if (!result.Applied || result.Token is not { } token)
        {
            var miss = RetryMiss.Decide(task, result);
            if (miss.ReleaseGuard)
            {
                guard.Release(detail.ChannelId, task.Id);
            }
            if (miss.Outcome == RetryOutcome.Busy && (await channels.GetAsync(detail.ChannelId, stopping))?.Status != "active")
            {
                return RetryOutcome.Inactive;
            }
            return miss.Outcome;
        }

        var request = new DispatchRequest(task.Id, task.TaskType, task.TaskDetailJson, token, detail.Execution);
        return await SendAsync(target.NodeId, request, stopping);
    }

    /// <summary>发送与回写共用已确认的派发代次，超时由下行通道控制。</summary>
    private async Task<RetryOutcome> SendAsync(Guid nodeId, DispatchRequest request, CancellationToken stopping)
    {
        var id = request.TaskId;
        var token = request.DispatchToken;
        if (!await dispatcher.DispatchAsync(nodeId, request, stopping))
        {
            const string reason = "手动重试推送失败";
            AdminLog.DispatchFailed(logger, id, nodeId, reason);
            var failure = await tasks.MarkPushFailedAsync(id, token, reason, stopping);
            return failure.Applied ? RetryOutcome.DispatchFailed : RetryOutcome.Conflict;
        }

        var pushed = await tasks.MarkPushedAsync(id, token, stopping);
        // 若节点先于推送回写进入运行状态，仅在仍是本次代次时承认本次派发。
        if (pushed.Applied)
        {
            return RetryOutcome.Dispatched;
        }
        var current = pushed.Task;
        return current is { Status: "pushed" or "running" or "success" or "run_failed" } &&
            AdminJson.Deserialize<TaskExtraView>(current.ExtraJson)?.DispatchToken == token.Value
            ? RetryOutcome.Dispatched : RetryOutcome.Conflict;
    }
}
