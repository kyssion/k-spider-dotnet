using KSpider.Admin.Common.Json;
using KSpider.Admin.Common.Logging;
using KSpider.Admin.Repository.Abstractions;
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
///         探测策略：只有 pushed / running 需要先探测；探测在单次超时内最多尝试
///         <c>ProbeAttempts</c> 次，全部失败才认为节点不可达，避免网络抖动造成双跑。
///     </para>
///     <para>
///         重派策略：明确失败且冷却后才允许原节点兜底；其余场景没有其他节点时保留任务，
///         等下一轮或人工处理。达到 <c>MaxFailCount</c> 后转 abandoned。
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
    ///     扫描并处理超过无活动超时的非终态任务。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task ReconcileStaleTasksAsync(CancellationToken cancellationToken)
    {
        // update_time 由数据库生成。宿主机时钟超前也不能让刚失败的任务立即耗尽重派额度。
        var before = (await tasks.GetDatabaseUtcNowAsync(cancellationToken)).AddSeconds(-_options.InactivityTimeoutSeconds);
        if (_after is null || before < _cutoffUtc)
        {
            // 数据库时间回拨时重开一轮，不能提前重试尚在冷却的任务。
            _cutoffUtc = before;
            _after = null;
        }

        var staleTasks = await tasks.FindStaleAsync(_cutoffUtc, _options.ScanBatchSize, cancellationToken, _after);
        if (staleTasks.Count == 0 && _after is not null)
        {
            // 上轮恰好整页时，当前节拍仍有完整处理预算。
            _after = null;
            _cutoffUtc = before;
            staleTasks = await tasks.FindStaleAsync(_cutoffUtc, _options.ScanBatchSize, cancellationToken);
        }
        foreach (var task in staleTasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 探测异常也不能使余下所有渠道永久排在同一行后面。
            _after = (task.UpdateTime, task.Id);
            await ReconcileTaskAsync(task, cancellationToken);
        }
        if (staleTasks.Count < _options.ScanBatchSize)
        {
            _after = null;
        }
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
        foreach (var task in nodeTasks)
        {
            // 判死到查询之间可能已有新连接接单。此时由常规探测核对旧任务。
            if (nodeDirectory.TryGet(nodeId, out _))
            {
                return;
            }
            await RedispatchOrAbandonAsync(task, "节点判死", cancellationToken);
        }
    }

    private async Task ReconcileTaskAsync(SysTaskRecord task, CancellationToken cancellationToken)
    {
        if (!AdminTaskStatusExtensions.TryParse(task.Status, out var status) || status.IsTerminal())
        {
            return;
        }

        if (status is AdminTaskStatus.Pushed or AdminTaskStatus.Running)
        {
            var alive = await ProbeAsync(task, cancellationToken);
            if (alive)
            {
                // 节点仍存活：长任务可能只是还没回报进度，不在这里误杀。
                return;
            }

            AdminLog.ProbeFailed(logger, task.Id, task.NodeId);
        }

        await RedispatchOrAbandonAsync(task, "任务超时或节点不可达", cancellationToken, cooled: true);
    }

    private async Task RedispatchOrAbandonAsync(
        SysTaskRecord task,
        string reason,
        CancellationToken cancellationToken,
        bool cooled = false)
    {
        if (!AdminTaskStatusExtensions.TryParse(task.Status, out var status) || status.IsTerminal())
        {
            return;
        }

        var detail = TaskDetail.ReadForDispatch(task.TaskDetailJson);
        if (detail is null)
        {
            AdminLog.ReconciliationInvalidField(logger, task.Id, "task_detail");
            return;
        }

        TaskExtraView? extra;
        try
        {
            extra = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson);
        }
        catch (System.Text.Json.JsonException)
        {
            // 异常计数不能按零次重试处理，否则坏任务可能反复执行。
            extra = null;
        }
        if (extra is null || extra.FailCount < 0)
        {
            AdminLog.ReconciliationInvalidField(logger, task.Id, "extra");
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
        if (selected is null && cooled && status is AdminTaskStatus.PushFailed or AdminTaskStatus.RunFailed
            && nodeDirectory.TryGet(task.NodeId, out var previous) && previous.NodeType == NodeTypes.Crawler)
        {
            selected = nodeSelector.Select([previous], detail.Execution);
        }
        if (selected is null)
        {
            AdminLog.ReconciliationNoNode(logger, task.Id, detail.ChannelId, reason);
            return;
        }

        var result = await adminTasks.TryRedispatchAsync(
            task,
            selected.NodeId,
            _options.MaxFailCount,
            cancellationToken);

        if (result.Outcome == TaskTransitionOutcome.FailLimitReached)
        {
            await adminTasks.TryAbandonAsync(task, reason, cancellationToken);
            return;
        }

        if (!result.Applied || result.Token is null)
        {
            AdminLog.ReconciliationNoNode(logger, task.Id, detail.ChannelId, "任务状态已变化或缺少新 token");
            return;
        }

        if (!roundGuard.TryAcquire(detail.ChannelId, task.Id))
        {
            AdminLog.ReconciliationNoNode(logger, task.Id, detail.ChannelId, "同渠道已有其他任务");
            return;
        }

        var request = new DispatchRequest(task.Id, task.TaskType, task.TaskDetailJson, result.Token.Value, detail.Execution);
        var sent = await dispatcher.DispatchAsync(selected.NodeId, request, cancellationToken);
        if (sent)
        {
            await adminTasks.MarkPushedAsync(task.Id, result.Token.Value, cancellationToken);
            return;
        }

        AdminLog.DispatchFailed(logger, task.Id, selected.NodeId, "重派下行写入失败");
        await adminTasks.MarkPushFailedAsync(
            task.Id,
            result.Token.Value,
            "重派下行写入失败",
            cancellationToken);
    }

    /// <summary>
    ///     按 K/T 策略探测任务所在节点。
    /// </summary>
    /// <remarks>
    ///     单次探测使用独立超时，整体尝试次数与间隔来自配置；任一次存活即返回 true。
    ///     调用方退出时立即取消剩余重试，不拖住宿主关闭。
    /// </remarks>
    private async Task<bool> ProbeAsync(SysTaskRecord task, CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(
            Math.Max(1, _options.ProbeWindowSeconds / _options.ProbeAttempts));

        for (var attempt = 0; attempt < _options.ProbeAttempts; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(_options.ProbeTimeoutSeconds));
                var result = await probe.ProbeAsync(task.NodeId, task.Id, timeout.Token);
                if (result.Alive)
                {
                    return true;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // 单次探测超时，进入下一次重试。
            }

            if (attempt + 1 < _options.ProbeAttempts)
            {
                await Task.Delay(delay, timeProvider, cancellationToken);
            }
        }

        return false;
    }
}
