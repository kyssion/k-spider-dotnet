using KSpider.Admin.Common.Json;
using KSpider.Admin.Common.Logging;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.Extensions.Logging;

namespace KSpider.Admin.Tasks;

/// <summary>
///     admin 侧任务生命周期入口。
/// </summary>
/// <remarks>
///     <para>
///         职责边界：admin 只写“推送系”状态（pushing / pushed / push_failed）、取消、重派与放弃；
///         running / success / run_failed 由节点直接写数据库，admin 收到 task_result 时只校验 token
///         并释放同渠道互斥，绝不替节点写终态。
///     </para>
///     <para>
///         并发边界：所有状态迁移最终都落到 <see cref="ITaskRepository" /> 的条件更新；
///         本服务先读当前状态只用于给出可读的错误结果，真正的竞态由 SQL 条件与派发 token 兜底。
///         因此调用方必须把 <see cref="TaskTransitionOutcome.Conflict" /> 当作“状态已变化”，
///         而不是系统错误。
///     </para>
/// </remarks>
/// <param name="tasks">任务仓储；所有状态写入都必须经过它。</param>
/// <param name="dispatcher">下行派发抽象；取消时发送快路径通知，失败不改变已完成的取消结果。</param>
/// <param name="terminalObservers">终态观察者；调度器用它释放同渠道互斥。</param>
/// <param name="logger">结构化日志。</param>
public sealed class AdminTaskService(
    ITaskRepository tasks,
    INodeDispatcher dispatcher,
    IEnumerable<ITaskTerminalObserver> terminalObservers,
    ILogger<AdminTaskService> logger) : IAdminTaskService
{
    /// <summary>
    ///     创建一个待派发任务包。
    /// </summary>
    /// <remarks>
    ///     生成新的 <see cref="DispatchToken" /> 并写入 extra；插入后状态为 pushing。
    ///     调用方随后必须使用返回记录中的 token 派发，失败时调用 <see cref="MarkPushFailedAsync" />。
    /// </remarks>
    /// <param name="plan">任务计划；channel_id、batch_limit 必须有效。</param>
    /// <param name="nodeId">目标执行节点；sys_task.node_id 为 NOT NULL，因此必须先选节点。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>刚插入的任务记录。</returns>
    /// <exception cref="ArgumentException">TaskPlan 与 TaskDetail 的 channel_id 不一致。</exception>
    /// <exception cref="ArgumentOutOfRangeException">batch_limit 不是正数。</exception>
    public async Task<SysTaskRecord> CreateForDispatchAsync(
        TaskPlan plan,
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        if (plan.Detail.ChannelId != plan.ChannelId)
        {
            throw new ArgumentException("TaskPlan 的 channel_id 与 TaskDetail 不一致", nameof(plan));
        }

        if (plan.Detail.BatchLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(plan), "batch_limit 必须大于 0");
        }

        var token = DispatchToken.New();
        var insert = new SysTaskInsert(
            nodeId,
            plan.TaskType,
            plan.DetailJson(),
            AdminTaskStatus.Pushing.ToDbValue(),
            AdminJson.Serialize(new TaskExtraWrite(token.Value, 0)),
            plan.ChannelId, plan.ChannelUpdatedAt)
        {
            Scheduled = plan.Scheduled,
        };

        var task = await tasks.InsertAsync(insert, cancellationToken);
        AdminLog.TaskCreated(logger, task.Id, plan.ChannelId, nodeId, plan.TaskType, token.Value);

        return task;
    }

    /// <summary>
    ///     把任务从 pushing 标记为 pushed。
    /// </summary>
    /// <remarks>
    ///     节点可能在 admin 写 pushed 之前就收到 task_dispatch 并写入 running；
    ///     因此返回 <see cref="TaskTransitionOutcome.Conflict" /> 不一定代表失败，调用方应重新读取状态，
    ///     不要据此重派或放弃任务。
    /// </remarks>
    /// <param name="taskId">任务主键。</param>
    /// <param name="token">本次派发 token。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态迁移结果。</returns>
    public async Task<TaskTransitionResult> MarkPushedAsync(
        long taskId,
        DispatchToken token,
        CancellationToken cancellationToken)
    {
        var applied = await tasks.TryMarkPushedAsync(taskId, token.Value, cancellationToken);
        if (applied)
        {
            return new TaskTransitionResult(TaskTransitionOutcome.Applied);
        }

        return await ConflictAsync(taskId, cancellationToken);
    }

    /// <summary>
    ///     把任务从 pushing 标记为 push_failed。
    /// </summary>
    /// <param name="taskId">任务主键。</param>
    /// <param name="token">本次派发 token。</param>
    /// <param name="failure">失败原因；会截断后写入 extra.last_error。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态迁移结果。</returns>
    public async Task<TaskTransitionResult> MarkPushFailedAsync(
        long taskId,
        DispatchToken token,
        string failure,
        CancellationToken cancellationToken)
    {
        var applied = await tasks.TryMarkPushFailedAsync(
            taskId,
            token.Value,
            FormatReason(failure),
            cancellationToken);
        if (applied)
        {
            return new TaskTransitionResult(TaskTransitionOutcome.Applied);
        }

        return await ConflictAsync(taskId, cancellationToken);
    }

    /// <summary>
    ///     取消一个非终态任务。
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         先做数据库条件更新，再尽力发送 task_cancel 快路径通知。
    ///         通知失败不回滚取消：节点的终态写入会因状态已是 cancelled 或 token 不匹配而失败，
    ///         取消结果仍然收敛。
    ///     </para>
    ///     <para>
    ///         更新成功后立即通知终态观察者释放同渠道互斥；observer 使用独立于请求的取消令牌，
    ///         避免调用方断开连接时把互斥留死。
    ///     </para>
    /// </remarks>
    /// <param name="taskId">任务主键。</param>
    /// <param name="reason">取消原因；会截断后写入 extra.last_error。</param>
    /// <param name="cancellationToken">数据库操作的取消令牌。</param>
    /// <returns>状态迁移结果；已取消时幂等返回 Applied。</returns>
    public async Task<TaskTransitionResult> TryCancelAsync(
        long taskId,
        string reason,
        CancellationToken cancellationToken)
    {
        var task = await tasks.GetAsync(taskId, cancellationToken);
        if (task is null)
        {
            return new TaskTransitionResult(TaskTransitionOutcome.NotFound);
        }

        if (!AdminTaskStatusExtensions.TryParse(task.Status, out var current))
        {
            return new TaskTransitionResult(TaskTransitionOutcome.InvalidTransition, task);
        }

        if (current == AdminTaskStatus.Cancelled)
        {
            return new TaskTransitionResult(TaskTransitionOutcome.Applied, task);
        }

        if (!TaskStateMachine.CanTransition(current, AdminTaskStatus.Cancelled, TransitionActor.Admin))
        {
            return new TaskTransitionResult(TaskTransitionOutcome.InvalidTransition, task);
        }

        var storedReason = FormatReason(reason);
        var applied = await tasks.TryCancelAsync(taskId, storedReason, cancellationToken);
        if (!applied)
        {
            return await ConflictAsync(taskId, cancellationToken);
        }

        // 任务编号与所属渠道不随重派改变。先释放本任务的互斥，不能让通知链路的故障挡住后续调度。
        var channelId = await NotifyTerminalAsync(task);
        var cancelled = await ReadCancelledAsync(taskId);
        if (cancelled is not null)
        {
            await SendCancellationAsync(cancelled);
        }
        AdminLog.TaskTransitionApplied(logger, taskId, channelId, "cancelled", storedReason);
        return new TaskTransitionResult(TaskTransitionOutcome.Applied, cancelled);
    }

    /// <summary>取消按任务编号生效，预读后可能已换代。终态不会再换代，只能用已取消行的节点和令牌通知。</summary>
    private async Task<SysTaskRecord?> ReadCancelledAsync(long taskId)
    {
        try
        {
            var current = await tasks.GetAsync(taskId, CancellationToken.None);
            return current?.Status == AdminTaskStatus.Cancelled.ToDbValue() ? current : null;
        }
        catch (KDbException error)
        {
            // 更新已经成功。复核失败时沿用节点的归属检查兜底，禁止猜测旧节点或引导调用方重发。
            AdminLog.ItemFailed(logger, "取消后核对派发归属", taskId, error.GetBaseException().GetType().Name);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<TaskTransitionResult> TryRedispatchAsync(
        SysTaskRecord task, Guid nodeId, int maxFailCount, CancellationToken cancellationToken)
    {
        if (!AdminTaskStatusExtensions.TryParse(task.Status, out var current) ||
            !TaskStateMachine.CanTransition(current, AdminTaskStatus.Pushing, TransitionActor.Admin))
        {
            return new TaskTransitionResult(TaskTransitionOutcome.InvalidTransition, task);
        }

        var extra = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson);
        if (extra is null || extra.FailCount >= maxFailCount)
        {
            return new TaskTransitionResult(TaskTransitionOutcome.FailLimitReached, task);
        }

        var token = DispatchToken.New();
        if (!await tasks.TryRedispatchAsync(task, nodeId, token.Value, cancellationToken))
        {
            return await ConflictAsync(task.Id, cancellationToken);
        }
        if (logger.IsEnabled(LogLevel.Information))
        {
            var channelId = ChannelIdOf(task);
            AdminLog.ReconciliationRedispatch(logger, task.Id, channelId, nodeId, extra.FailCount + 1, token.Value);
        }
        return new TaskTransitionResult(TaskTransitionOutcome.Applied, task, token);
    }

    /// <inheritdoc />
    public async Task<TaskTransitionResult> TryManualRetryAsync(
        SysTaskRecord task, Guid nodeId, CancellationToken cancellationToken)
    {
        // 手动操作不能接管运行中的任务，也不能重新打开任何终态。
        if (!TaskStateMachine.CanRetryManually(task.Status) || task.TaskType != TaskTypes.ChannelRound)
        {
            return new TaskTransitionResult(TaskTransitionOutcome.InvalidTransition, task);
        }

        var token = DispatchToken.New();
        if (!await tasks.TryRedispatchAsync(task, nodeId, token.Value, cancellationToken, manual: true))
        {
            return await ConflictAsync(task.Id, cancellationToken);
        }
        if (logger.IsEnabled(LogLevel.Information))
        {
            var channelId = ChannelIdOf(task);
            AdminLog.ManualRetry(logger, task.Id, channelId, nodeId);
        }
        return new TaskTransitionResult(TaskTransitionOutcome.Applied, task, token);
    }

    /// <inheritdoc />
    public async Task<TaskTransitionResult> TryAbandonAsync(
        SysTaskRecord task, string reason, CancellationToken cancellationToken)
    {
        var taskId = task.Id;
        if (!AdminTaskStatusExtensions.TryParse(task.Status, out var current))
        {
            return new TaskTransitionResult(TaskTransitionOutcome.InvalidTransition, task);
        }

        if (current == AdminTaskStatus.Abandoned)
        {
            return new TaskTransitionResult(TaskTransitionOutcome.Applied, task);
        }

        if (!TaskStateMachine.CanTransition(current, AdminTaskStatus.Abandoned, TransitionActor.Admin))
        {
            return new TaskTransitionResult(TaskTransitionOutcome.InvalidTransition, task);
        }

        var storedReason = FormatReason(reason);
        var applied = await tasks.TryAbandonAsync(task, storedReason, cancellationToken);
        if (!applied)
        {
            return await ConflictAsync(taskId, cancellationToken);
        }

        var channelId = await NotifyTerminalAsync(task);
        AdminLog.ReconciliationAbandoned(logger, taskId, channelId, storedReason);
        if (current.MayBeHeldByNode())
        {
            await SendCancellationAsync(task);
        }
        return new TaskTransitionResult(TaskTransitionOutcome.Applied, task);
    }

    // 只在条件更新成功后通知旧代次，传输失败或历史令牌损坏不能撤销已提交的终态。
    private async Task SendCancellationAsync(SysTaskRecord task)
    {
        try
        {
            var token = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson)?.DispatchToken;
            if (!string.IsNullOrWhiteSpace(token) && !await dispatcher.CancelAsync(task.NodeId,
                new CancelRequest(task.Id, DispatchToken.From(token)), CancellationToken.None))
            {
                AdminLog.TaskCancelSendFailed(logger, task.Id, task.NodeId);
            }
        }
        catch (Exception)
        {
            AdminLog.TaskCancelSendFailed(logger, task.Id, task.NodeId);
        }
    }

    /// <summary>
    ///     处理节点上报的执行结果。
    /// </summary>
    /// <remarks>
    ///     节点直接写库，admin 校验令牌与已持久化的运行结果。只有库内终态才通知观察者释放互斥。
    ///     运行失败仍等待重派。节点尚未写入结果时交给对账扫描兜底。
    /// </remarks>
    /// <param name="taskId">任务主键。</param>
    /// <param name="token">节点回报携带的派发 token。</param>
    /// <param name="nodeStatus">节点自报状态，用于识别本代失败回报。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态迁移结果。</returns>
    public async Task<TaskTransitionResult> ObserveNodeResultAsync(
        long taskId,
        DispatchToken token,
        AdminTaskStatus nodeStatus,
        CancellationToken cancellationToken)
    {
        var task = await tasks.GetAsync(taskId, cancellationToken);
        if (task is null)
        {
            return new TaskTransitionResult(TaskTransitionOutcome.NotFound);
        }

        var extra = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson);
        if (extra?.DispatchToken is null ||
            !string.Equals(extra.DispatchToken, token.Value, StringComparison.Ordinal))
        {
            AdminLog.TaskStaleResult(logger, taskId, token.Value);
            return new TaskTransitionResult(TaskTransitionOutcome.Conflict, task);
        }

        // 运行失败已落库时本次执行结束，任务本身仍可重派。旧代次回报必须先通过上面的令牌校验。
        if (nodeStatus == AdminTaskStatus.RunFailed && task.Status == nodeStatus.ToDbValue())
        {
            return new TaskTransitionResult(TaskTransitionOutcome.Applied, task);
        }

        if (!AdminTaskStatusExtensions.TryParse(task.Status, out var current) || !current.IsTerminal())
        {
            // 节点回报终态但数据库尚未落地：交给对账重试，admin 不替节点写终态。
            AdminLog.TaskResultMismatch(logger, taskId, nodeStatus.ToDbValue(), task.Status);
            return new TaskTransitionResult(TaskTransitionOutcome.Conflict, task);
        }

        await NotifyTerminalAsync(task);
        return new TaskTransitionResult(TaskTransitionOutcome.Applied, task);
    }

    /// <summary>
    ///     读取任务当前记录。
    /// </summary>
    /// <param name="taskId">任务主键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任务记录；不存在时返回 null。</returns>
    public Task<SysTaskRecord?> GetAsync(long taskId, CancellationToken cancellationToken)
    {
        return tasks.GetAsync(taskId, cancellationToken);
    }

    private async Task<TaskTransitionResult> ConflictAsync(long taskId, CancellationToken cancellationToken)
    {
        var current = await tasks.GetAsync(taskId, cancellationToken);
        return current is null
            ? new TaskTransitionResult(TaskTransitionOutcome.NotFound)
            : new TaskTransitionResult(TaskTransitionOutcome.Conflict, current);
    }

    /// <summary>按任务编号释放互斥，返回同一次解析的渠道号供迁移日志使用。</summary>
    private async Task<long> NotifyTerminalAsync(SysTaskRecord task)
    {
        var channelId = ChannelIdOf(task);
        if (channelId <= 0)
        {
            AdminLog.TaskDetailMissing(logger, task.Id);
            return channelId;
        }

        foreach (var observer in terminalObservers)
        {
            try
            {
                // 互斥释放属于本地快速操作，不跟随 HTTP/gRPC 请求取消，避免请求断开后留下死锁。
                await observer.OnTaskTerminalAsync(task.Id, channelId, CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AdminLog.TaskObserverFailed(
                    logger,
                    exception,
                    task.Id,
                    channelId,
                    observer.GetType().Name);
            }
        }
        return channelId;
    }

    private static long ChannelIdOf(SysTaskRecord task) => TaskDetail.ChannelOf(task.TaskDetailJson);

    /// <summary>沿用 2000 个 UTF-16 码元的上限，避免截断代理对或把 PostgreSQL 不接受的空字符传给仓储。</summary>
    private static string FormatReason(string value)
    {
        const int maxLength = 2000;
        if (value.Length > maxLength)
        {
            var length = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
            value = value[..length];
        }
        return value.Replace('\0', '\uFFFD');
    }

    /// <summary>
    ///     创建任务时写入 extra 的最小结构；后续由仓储在 SQL 中增量合并。
    /// </summary>
    private sealed record TaskExtraWrite(string DispatchToken, int FailCount);
}
