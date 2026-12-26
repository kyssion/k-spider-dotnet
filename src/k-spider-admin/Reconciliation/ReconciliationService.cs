using KSpider.Admin.Common.Logging;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KSpider.Admin.Reconciliation;

/// <summary>
///     对账领域逻辑：只处理非终态任务，探测存活节点，重派或放弃。
/// </summary>
/// <remarks>
///     <para>
///         对账是调度循环的“修复器”：调度负责首次派发，对账负责发现卡住/失联/失败的任务，
///         并按探测结果决定保留、重派或放弃。所有状态写入仍经过 <see cref="IAdminTaskService" />，
///         避免对账和 API 各自实现一套状态机。
///     </para>
///     <para>
///         推送中、已推送和运行中的任务按页探测。确认未持有至少需要两次明确否认，
///         传输失败或无响应只能视为未知。
///     </para>
///     <para>
///         重派策略：明确失败且冷却后才允许原节点兜底；失去持有者且无人接手或超过整轮时限时条件终结。达到 <c>MaxFailCount</c> 后转 abandoned。
///     </para>
/// </remarks>
/// <param name="tasks">任务仓储；只读取非终态任务。</param>
/// <param name="adminTasks">admin 侧任务生命周期入口。</param>
/// <param name="probe">节点探测抽象。</param>
/// <param name="nodeDirectory">在线节点目录。</param>
/// <param name="dispatcher">下行派发抽象。</param>
/// <param name="roundGuard">同渠道互斥；重派后继续持有。</param>
/// <param name="nodeSelector">节点选择策略。</param>
/// <param name="options">对账参数。</param>
/// <param name="timeProvider">可测试时钟。</param>
/// <param name="logger">结构化日志。</param>
public sealed class ReconciliationService(
    ITaskRepository tasks,
    IAdminTaskService adminTasks,
    IProbeService probe,
    INodeDirectory nodeDirectory,
    INodeDispatcher dispatcher,
    ChannelRoundGuard roundGuard,
    NodeSelector nodeSelector,
    IOptions<ReconciliationOptions> options,
    TimeProvider timeProvider,
    ILogger<ReconciliationService> logger) : IReconciliationService
{
    private readonly ReconciliationOptions _options = options.Value;

    // 仅由串行的 ReconciliationLoop 推进。节点判死走独立查询，不参与分页。
    private (DateTime UpdatedAt, long Id)? _after;
    private DateTime _cutoffUtc;

    /// <summary>
    ///     扫描并处理无活动超时或整轮到期的非终态任务。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task ReconcileStaleTasksAsync(CancellationToken cancellationToken)
    {
        // update_time 由数据库生成。宿主机时钟超前也不能让刚失败的任务立即耗尽重派额度。
        var now = await tasks.GetDatabaseUtcNowAsync(cancellationToken);
        var before = now.AddSeconds(-_options.InactivityTimeoutSeconds);
        if (_after is null || before < _cutoffUtc)
        {
            // 数据库时间回拨时重开一轮，不能提前重试尚在冷却的任务。
            _cutoffUtc = before;
            _after = null;
        }

        var staleTasks = await tasks.FindStaleAsync(_cutoffUtc, _options.ScanBatchSize, cancellationToken, _after,
            _cutoffUtc.AddSeconds(_options.InactivityTimeoutSeconds));
        if (staleTasks.Count == 0 && _after is not null)
        {
            // 上轮恰好整页时，当前节拍仍有完整处理预算。
            _after = null;
            _cutoffUtc = before;
            staleTasks = await tasks.FindStaleAsync(_cutoffUtc, _options.ScanBatchSize, cancellationToken, observedAt: now);
        }
        // 先终结已到期的任务，不能让同页其他节点的探测超时延长其占用时间。
        var expired = staleTasks.Where(t => Expired(t, now)).ToArray();
        foreach (var task in expired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await adminTasks.TryAbandonAsync(task, "超过整轮运行时限", cancellationToken);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested
                && error is not KDbException { IsUnavailable: true })
            {
                AdminLog.ItemFailed(logger, "任务到期", task.Id, error.GetBaseException().GetType().Name);
            }
        }
        var remaining = staleTasks.ExceptBy(expired.Select(t => t.Id), t => t.Id).ToArray();
        var probes = await ProbePageAsync(remaining, cancellationToken);
        foreach (var task in remaining)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!probes.TryGetValue(task.Id, out var result) || result is { Alive: false })
                {
                    if (result.HasValue)
                    {
                        AdminLog.ProbeFailed(logger, task.Id, task.NodeId);
                    }
                    await RedispatchOrAbandonAsync(task, "任务超时或节点不可达", cancellationToken, cooled: true, notHeld: result?.NotHeld == true);
                }
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested
                && error is not KDbException { IsUnavailable: true })
            {
                AdminLog.ItemFailed(logger, "任务对账", task.Id, error.GetBaseException().GetType().Name);
            }
        }
        // 只有整页处理完成才推进游标，过期项也参与原始页尾定位。
        _after = staleTasks.Count < _options.ScanBatchSize ? null : (staleTasks[^1].UpdateTime, staleTasks[^1].Id);
    }

    /// <summary>
    ///     立即重派某个失联节点名下的任务。
    /// </summary>
    /// <remarks>
    ///     节点心跳超时后由 <see cref="NodeHealthMonitor" /> 调用；不等待任务自然过期，
    ///     让故障恢复更快，同时避免把任务派回已判死的节点。
    /// </remarks>
    /// <param name="nodeId">已判死的节点标识。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task RequeueNodeTasksAsync(Guid nodeId, CancellationToken cancellationToken)
    {
        var nodeTasks = await tasks.FindNonTerminalByNodeAsync(nodeId, cancellationToken);
        var now = await tasks.GetDatabaseUtcNowAsync(cancellationToken);
        foreach (var task in nodeTasks)
        {
            // 判死到查询之间可能已有新连接接单。此时由常规探测核对旧任务。
            if (nodeDirectory.TryGet(nodeId, out _))
            {
                return;
            }
            if (Expired(task, now))
            {
                await adminTasks.TryAbandonAsync(task, "超过整轮运行时限", cancellationToken);
                continue;
            }
            await RedispatchOrAbandonAsync(task, "节点判死", cancellationToken);
        }
    }

    private static bool Expired(SysTaskRecord task, DateTime now) =>
        task.TaskType == TaskTypes.ChannelRound && task.NodeId != Guid.Empty &&
        TaskDetail.ReadDispatchIdentity(task.ExtraJson) is not null && TaskDetail.VerifiedLimit(task.TaskDetailJson) is int seconds &&
        (now - task.CreateTime).TotalSeconds >= seconds;

    private async Task RedispatchOrAbandonAsync(
        SysTaskRecord task,
        string reason,
        CancellationToken cancellationToken,
        bool cooled = false, bool notHeld = false)
    {
        if (!AdminTaskStatusExtensions.TryParse(task.Status, out var status) || status.IsTerminal())
        {
            return;
        }

        var detail = TaskDetail.ReadForDispatch(task.TaskDetailJson);
        if (detail is null || detail.RoundType != RoundTypes.List || task.TaskType != TaskTypes.ChannelRound)
        {
            AdminLog.ReconciliationInvalidField(logger, task.Id, "task_detail");
            return;
        }

        // 缺少代次时不能证明重派和终结针对同一次执行，保留现场交给人工核对。
        var extra = TaskDetail.ReadDispatchIdentity(task.ExtraJson);
        if (extra is null || task.NodeId == Guid.Empty)
        {
            AdminLog.ReconciliationInvalidField(logger, task.Id, "extra");
            return;
        }

        // 到期在探测前处理。暂停不消耗次数，也不能因没有接手节点或已达上限而提前放弃。
        if (task.ChannelStatus == "paused")
        {
            return;
        }
        if (task.ChannelStatus == "retired")
        {
            // 判死和探测无应答都不足以证明原执行已结束，仍持有或归属未知时等原时限。
            if (notHeld || status is AdminTaskStatus.PushFailed or AdminTaskStatus.RunFailed)
            {
                await adminTasks.TryAbandonAsync(task, "渠道已退役，任务已失败或确认无人持有", cancellationToken);
            }
            return;
        }

        if (extra.FailCount >= _options.MaxFailCount)
        {
            await adminTasks.TryAbandonAsync(task, reason, cancellationToken);
            return;
        }

        // 探测失败/节点判死后不再回派同一节点；没有其他节点时留待下一轮或人工处理。
        var candidates = nodeDirectory.GetOnlineNodes(NodeTypes.Crawler)
            .Where(node => node.NodeId != task.NodeId)
            .ToList();
        var selected = nodeSelector.Select(candidates, detail.Execution);
        // 只有明确失败才说明上一轮已经结束。探测超时和判死均不能作为原节点重跑的依据。
        NodeSnapshot? fallback = null;
        if (cooled && status is AdminTaskStatus.PushFailed or AdminTaskStatus.RunFailed
            && nodeDirectory.TryGet(task.NodeId, out var previous) && previous.NodeType == NodeTypes.Crawler)
        {
            var original = nodeSelector.Select([previous], detail.Execution);
            if (selected is null)
            {
                selected = original;
            }
            else if (status == AdminTaskStatus.RunFailed && detail.Execution?.WriteMode == "skip")
            {
                fallback = original;
            }
        }
        if (selected is null)
        {
            // 满载属于暂时没有名额，不能当成永久没有兼容节点。
            if (notHeld && !candidates.Any(n => n.CanExecute(detail.Execution)))
            {
                await adminTasks.TryAbandonAsync(task, "节点连续确认未持有且无其他兼容节点", cancellationToken);
                return;
            }
            AdminLog.ReconciliationNoNode(logger, task.Id, detail.ChannelId, reason);
            return;
        }

        // 先清理可能滞留的旧占用。冲突时在改变代次之前退出，尚未恢复的占用仍由仓储锁后复核。
        if (roundGuard.TryGetActiveTaskId(detail.ChannelId, out var holder) && holder != task.Id &&
            await roundGuard.IsStillRunningAsync(detail.ChannelId, tasks, cancellationToken))
        {
            AdminLog.ReconciliationNoNode(logger, task.Id, detail.ChannelId, $"同渠道已有任务 #{holder}");
            return;
        }

        var (target, result) = await nodeSelector.AssignRetryAsync(task, detail.Execution, selected, candidates,
            id => adminTasks.TryRedispatchAsync(task, id, _options.MaxFailCount, cancellationToken), fallback);

        if (result.Outcome == TaskTransitionOutcome.FailLimitReached)
        {
            await adminTasks.TryAbandonAsync(task, reason, cancellationToken);
            return;
        }

        if (!result.Applied || result.Token is null)
        {
            AdminLog.ReconciliationNoNode(logger, task.Id, detail.ChannelId, "任务或渠道状态变化、主机冷却或许可待核对、节点满载或缺少新派发标识");
            return;
        }

        if (!roundGuard.TryAcquire(detail.ChannelId, task.Id))
        {
            AdminLog.ReconciliationNoNode(logger, task.Id, detail.ChannelId, "同渠道已有其他任务");
            return;
        }

        var request = new DispatchRequest(task.Id, task.TaskType, task.TaskDetailJson, result.Token.Value, detail.Execution);
        var sent = await dispatcher.DispatchAsync(target.NodeId, request, cancellationToken);
        if (sent)
        {
            await adminTasks.MarkPushedAsync(task.Id, result.Token.Value, cancellationToken);
            return;
        }

        AdminLog.DispatchFailed(logger, task.Id, target.NodeId, "重派下行写入失败");
        await adminTasks.MarkPushFailedAsync(
            task.Id,
            result.Token.Value,
            "重派下行写入失败",
            cancellationToken);
    }

    /// <summary>一页共用轮间延迟。仅并发网络探测，写库和互斥仍由扫描线程负责。</summary>
    private async Task<Dictionary<long, ProbeResult?>> ProbePageAsync(
        IReadOnlyList<SysTaskRecord> page, CancellationToken ct)
    {
        var pending = page.Where(t => t.Status is "pushing" or "pushed" or "running").ToArray();
        var results = new Dictionary<long, ProbeResult?>();
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct };
        var delay = TimeSpan.FromSeconds(Math.Max(1, _options.ProbeWindowSeconds / _options.ProbeAttempts));
        for (var attempt = 0; attempt < Math.Max(2, _options.ProbeAttempts) && pending.Length > 0; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(_options.ProbeAttempts == 1 ? TimeSpan.FromSeconds(1) : delay, timeProvider, ct);
            }
            // 每个工作项独占数组槽位。全部结束后才更新字典，避免共享集合的并发写。
            var replies = new ProbeResult?[pending.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, pending.Length), parallel, async (i, token) =>
            {
                var task = pending[i];
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(_options.ProbeTimeoutSeconds));
                    replies[i] = await probe.ProbeAsync(task.NodeId, task.Id, timeout.Token);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested)
                {
                    replies[i] = new ProbeResult(false);
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    // 未预期的实现异常不作为重派依据，保留此任务等待下一轮。
                    AdminLog.ItemFailed(logger, "任务探测", task.Id, error.GetType().Name);
                }
            });
            for (var i = 0; i < pending.Length; i++)
            {
                // 一次未知就不足以证明整轮均明确否认。后续肯定应答仍可结束探测。
                var id = pending[i].Id;
                results[id] = replies[i] is { NotHeld: true } && attempt > 0 && results[id] is not { NotHeld: true }
                    ? new ProbeResult(false) : replies[i];
            }
            pending = pending.Where(t => results[t.Id] is { Alive: false } result &&
                (_options.ProbeAttempts > 1 || result.NotHeld)).ToArray();
        }
        return results;
    }
}
