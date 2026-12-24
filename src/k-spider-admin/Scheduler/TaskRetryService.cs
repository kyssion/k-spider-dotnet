using KSpider.Admin.Common.Json;
using KSpider.Admin.Common.Logging;
using KSpider.Admin.Repository.Abstractions;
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

        // 失败任务本来就持有互斥。争抢同一任务的请求由库内条件更新裁决，败方不能释放胜方的互斥。
        // 一旦开始换代，浏览器断开不能把任务遗留在 pushing。发送超时仍由下行通道执行。
        var stopping = lifetime.ApplicationStopping;
        var (target, result) = await selector.AssignRetryAsync(task, detail.Execution, node, candidates,
            candidate => tasks.TryManualRetryAsync(task, candidate, stopping));
        if (!result.Applied || result.Token is not { } token)
        {
            // 取消或清理可能早于本次取得互斥，失败方只能释放已复核为终态或不存在的同一任务。
            if (result.Outcome == TaskTransitionOutcome.NotFound)
            {
                guard.Release(detail.ChannelId, id);
                return RetryOutcome.NotFound;
            }
            if (result.Task is { } observed && AdminTaskStatusExtensions.TryParse(observed.Status, out var state) && state.IsTerminal())
            {
                guard.Release(detail.ChannelId, id);
            }
            // 原记录未变时，仍可能是渠道不可用、其他任务占用或候选节点均已满载。
            if (result.Outcome == TaskTransitionOutcome.Conflict && result.Task == task)
            {
                return (await channels.GetAsync(detail.ChannelId, stopping))?.Status == "active"
                    ? RetryOutcome.Busy : RetryOutcome.Inactive;
            }
            return RetryOutcome.Conflict;
        }

        var request = new DispatchRequest(id, task.TaskType, task.TaskDetailJson, token, detail.Execution);
        if (!await dispatcher.DispatchAsync(target.NodeId, request, stopping))
        {
            const string reason = "手动重试推送失败";
            AdminLog.DispatchFailed(logger, id, target.NodeId, reason);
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
