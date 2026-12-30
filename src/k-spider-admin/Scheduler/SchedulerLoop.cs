using System.Collections.Concurrent;
using System.Text.Json;
using KSpider.Admin.Common.Background;
using KSpider.Admin.Common.Json;
using KSpider.Admin.Common.Logging;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KSpider.Admin.Scheduler;

/// <summary>
///     中央调度循环：读 active 渠道 → 判断到期 → 建任务包 → 选节点 → 派发。
/// </summary>
/// <remarks>
///     <para>
///         单轮流程是“渠道级”的：同一渠道在 guard 持有时直接跳过，不会因为上一轮未结束而
///         重复建任务。首次运行恢复持久化进度与非终态任务的互斥映射，
///         因此 admin 重启不会丢失调度现场。
///     </para>
///     <para>
///         选节点在插入 sys_task 之前完成：表结构要求 node_id NOT NULL，先建任务再选节点
///         无法落库。没有兼容的在线 crawler 节点时本轮跳过，不产生无主任务。
///     </para>
///     <para>
///         派发失败只把任务置为 push_failed，guard 仍持有；后续由对账循环按超时重派，
///         避免调度循环自己实现重试策略。
///     </para>
/// </remarks>
/// <param name="channels">渠道读取仓储；只读取 status=active 的渠道。</param>
/// <param name="tasks">任务仓储；用于恢复最近运行时间与非终态任务。</param>
/// <param name="adminTasks">admin 侧任务生命周期入口。</param>
/// <param name="nodeDirectory">在线节点目录；来自 gRPC 连接注册表。</param>
/// <param name="dispatcher">下行派发抽象。</param>
/// <param name="roundGuard">同渠道互斥；启动时从非终态任务恢复。</param>
/// <param name="runtimeCache">进程内最近运行时间缓存。</param>
/// <param name="evaluator">schedule 到期判断。</param>
/// <param name="planner">任务计划生成器。</param>
/// <param name="nodeSelector">节点选择策略。</param>
/// <param name="options">调度循环配置。</param>
/// <param name="logger">结构化日志。</param>
public sealed class SchedulerLoop(
    IChannelRepository channels,
    ITaskRepository tasks,
    IAdminTaskService adminTasks,
    INodeDirectory nodeDirectory,
    INodeDispatcher dispatcher,
    ChannelRoundGuard roundGuard,
    ChannelRuntimeCache runtimeCache,
    ChannelScheduleEvaluator evaluator,
    TaskPlanner planner,
    NodeSelector nodeSelector,
    IOptions<SchedulerOptions> options,
    ILogger<SchedulerLoop> logger)
    : PeriodicBackgroundService(TimeSpan.FromSeconds(options.Value.TickSeconds), logger)
{
    private readonly RoundAdmission _admission = new(planner, nodeSelector);
    private readonly SemaphoreSlim _initializationLock = new(1, 1);
    // 在同一把锁内判断到期、检查互斥并建单，手动和定时请求不会同时越过检查。
    private readonly SemaphoreSlim[] _channels = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    // 只有提交结果不明的渠道需要重新读取持久化现场。读写均在对应渠道锁内完成。
    private readonly ConcurrentDictionary<long, byte> _uncertain = new();
    private volatile bool _initialized;

    /// <summary>
    ///     执行一轮调度。
    /// </summary>
    /// <remarks>
    ///     单轮内按渠道依次处理；单个渠道的异常不会中断其他渠道。数据库或 gRPC 的瞬时异常
    ///     由 <see cref="PeriodicBackgroundService" /> 捕获并在下一轮重试。
    /// </remarks>
    /// <param name="cancellationToken">宿主停止令牌。</param>
    protected override Task RunOnceAsync(CancellationToken cancellationToken) => ScanAsync(cancellationToken);

    /// <summary>全局读取失败交给宿主延迟重试，单渠道拒写仍允许后续渠道建单。</summary>
    internal async Task ScanAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureInitializedAsync(cancellationToken);

        var activeChannels = await channels.ListActiveForSchedulingAsync(cancellationToken);
        var availableNodes = nodeDirectory.GetOnlineNodes(NodeTypes.Crawler).ToList();
        // 恢复的历史任务用数据库创建时间，首次调度与后续调度都按同一个时钟比较。
        var now = new DateTimeOffset(await tasks.GetDatabaseUtcNowAsync(cancellationToken));
        runtimeCache.ClearInactiveWaits(activeChannels.Select(channel => channel.Id));

        // 有上限时按上次获派时间轮转，避免总是先扫描的短周期渠道占满名额。
        foreach (var channel in activeChannels.OrderBy(c => runtimeCache.GetLastRun(c.Id)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ChannelSchedule schedule;
            try
            {
                schedule = ChannelSchedule.Parse(channel.ScheduleJson);
            }
            catch (Exception exception) when (exception is JsonException or FormatException)
            {
                // 单渠道配置错误不能拖垮整个调度循环；记录后跳过，等运维修正配置。
                runtimeCache.ClearWait(channel.Id);
                AdminLog.ScheduleInvalid(logger, channel.Id, exception.Message);
                continue;
            }

            try
            {
                var result = await DispatchRoundAsync(channel, availableNodes, schedule, now, cancellationToken);
                if (result.NodeId is Guid nodeId)
                {
                    availableNodes = ConsumeNodeCapacity(availableNodes, nodeId);
                }
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested
                && error is not KDbException { IsUnavailable: true })
            {
                AdminLog.ItemFailed(logger, "渠道建单与派发", channel.Id, error.GetBaseException().GetType().Name);
            }
        }
    }

    /// <summary>手动请求只绕过到期判断，其余互斥和执行能力检查与自动轮次一致。</summary>
    internal async Task<(long? TaskId, string? Error)> RunChannelAsync(long id, CancellationToken ct)
    {
        await EnsureInitializedAsync(ct);
        var channel = await channels.GetAsync(id, ct);
        if (channel is null)
        {
            return (null, "not_found");
        }
        if (channel.Status != "active")
        {
            return (null, "渠道未启用");
        }
        var result = await DispatchRoundAsync(channel, nodeDirectory.GetOnlineNodes(NodeTypes.Crawler), null, default, ct);
        return (result.TaskId, result.Error);
    }

    // 仅已建单且由本轮持有的任务占用扫描内名额。未到期时整个结果为空。
    private readonly record struct RoundResult(long? TaskId = null, Guid? NodeId = null, string? Error = null);

    /// <summary>两种入口在同一把锁内恢复进度、复核互斥、建单并下发，避免同时越过准入检查。</summary>
    private async Task<RoundResult> DispatchRoundAsync(
        ChannelRecord channel, IReadOnlyList<NodeSnapshot> nodes, ChannelSchedule? schedule, DateTimeOffset now, CancellationToken ct)
    {
        var gate = _channels[channel.Id & 63];
        await gate.WaitAsync(ct);
        try
        {
            await RecoverUncertainRoundAsync(channel.Id, ct);
            // 先核对到期时间。未到期时不查任务表，也不提前校验下一轮采集规则。
            if (schedule is not null && !evaluator.IsDue(schedule, now, runtimeCache.GetLastRun(channel.Id), new DateTimeOffset(channel.UpdateTime)))
            {
                runtimeCache.ClearWait(channel.Id);
                return default;
            }
            if (await roundGuard.IsStillRunningAsync(channel.Id, tasks, ct))
            {
                runtimeCache.ClearWait(channel.Id);
                AdminLog.SchedulerSkipped(logger, channel.Id, "channel_round_in_progress");
                return new RoundResult(Error: "该渠道已有未结束任务");
            }

            var scheduled = schedule is not null;
            switch (_admission.Evaluate(channel, nodes, scheduled))
            {
                case RoundAdmission.InvalidRule:
                    runtimeCache.ClearWait(channel.Id);
                    AdminLog.ScheduleInvalid(logger, channel.Id, "采集规则无效");
                    return new RoundResult(Error: "validation");
                case RoundAdmission.Waiting wait:
                    return ObserveWait(channel.Id, scheduled, wait);
                case RoundAdmission.Ready ready:
                    // 建单之后必须完成派发或记录失败，手动入口不能因页面关闭中断后半段。
                    ct.ThrowIfCancellationRequested();
                    return await CreateAndDispatchAsync(channel, nodes, ready, scheduled ? ct : CancellationToken.None);
                default:
                    throw new InvalidOperationException("无法识别的调度准入结果");
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>只恢复结果不明的渠道。复核失败时保留标记，下次取得渠道锁后继续核对。</summary>
    private async Task RecoverUncertainRoundAsync(long channelId, CancellationToken ct)
    {
        if (!_uncertain.ContainsKey(channelId))
        {
            return;
        }

        var state = await tasks.RecoverRoundAsync(channelId, ct);
        if (state.LastRunAt is DateTime last)
        {
            runtimeCache.MarkStarted(channelId, new DateTimeOffset(last));
        }
        if (state.ActiveId is long pending)
        {
            roundGuard.TryAcquire(channelId, pending);
        }
        _uncertain.TryRemove(channelId, out _);
    }

    /// <summary>仅建单阶段的提交异常需要恢复进度。下发失败交给任务状态机和对账处理。</summary>
    private async Task<RoundResult> CreateAndDispatchAsync(ChannelRecord channel, IReadOnlyList<NodeSnapshot> nodes,
        RoundAdmission.Ready ready, CancellationToken ct)
    {
        (SysTaskRecord Task, Guid NodeId)? assignment;
        try
        {
            assignment = await TryAssignAsync(ready, nodes, channel.Waiting, ct);
        }
        catch (ChannelUnavailableException)
        {
            runtimeCache.ClearWait(channel.Id);
            AdminLog.SchedulerSkipped(logger, channel.Id, "channel_unavailable");
            // 另一管理端可能已推进进度，下次先恢复缓存再决定是否竞争。
            _uncertain[channel.Id] = 0;
            return new RoundResult(Error: "渠道状态或调度进度已变化，或已有未结束任务，请刷新后核对");
        }
        catch (KDbException error) when (error.MayHaveCommitted)
        {
            _uncertain[channel.Id] = 0;
            throw;
        }

        if (assignment is null)
        {
            return ObserveWait(channel.Id, ready.Plan.Scheduled, RoundAdmission.AtCapacity);
        }
        var (task, nodeId) = assignment.Value;
        runtimeCache.MarkStarted(channel.Id, new DateTimeOffset(task.CreateTime));
        if (!roundGuard.TryAcquire(channel.Id, task.Id))
        {
            await adminTasks.TryCancelAsync(task.Id, "round_guard_conflict", ct);
            return new RoundResult(Error: "渠道任务冲突");
        }

        await DispatchCreatedAsync(task, nodeId, ready.Plan, ct);
        return new RoundResult(task.Id, nodeId);
    }

    /// <summary>只有明确未建单的满载拒绝才允许换点。排除已试节点，候选耗尽时不推进调度时间。</summary>
    private async Task<(SysTaskRecord Task, Guid NodeId)?> TryAssignAsync(RoundAdmission.Ready ready,
        IReadOnlyList<NodeSnapshot> nodes, string[][] waiting, CancellationToken ct)
    {
        var node = ready.Node;
        while (node is not null)
        {
            try
            {
                var task = await adminTasks.CreateForDispatchAsync(ready.Plan, node.NodeId, ct);
                return (task, node.NodeId);
            }
            catch (NodeFullException)
            {
                nodes = nodes.Where(n => n.NodeId != node.NodeId).ToList();
                node = _admission.Select(nodes, ready.Plan, waiting);
            }
        }
        return null;
    }

    /// <summary>使用本次建单的令牌下发。节点可能先进入 running，条件写回不能覆盖该状态。</summary>
    private async Task DispatchCreatedAsync(SysTaskRecord task, Guid nodeId, TaskPlan plan, CancellationToken ct)
    {
        var extra = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson);
        if (extra?.DispatchToken is null)
        {
            AdminLog.TaskTokenMissing(logger, task.Id);
            return;
        }
        var token = DispatchToken.From(extra.DispatchToken);
        var request = new DispatchRequest(task.Id, task.TaskType, task.TaskDetailJson, token, plan.Detail.Execution);
        if (!await dispatcher.DispatchAsync(nodeId, request, ct))
        {
            AdminLog.DispatchFailed(logger, task.Id, nodeId, "gRPC 下行写入失败");
            await adminTasks.MarkPushFailedAsync(task.Id, token, "gRPC 下行写入失败", ct);
            return;
        }
        if (!(await adminTasks.MarkPushedAsync(task.Id, token, ct)).Applied)
        {
            AdminLog.SchedulerSkipped(logger, plan.ChannelId, "mark_pushed_conflict");
        }
    }

    /// <summary>仅定时扫描记录长期等待。手动操作只返回本次错误，不替换之前的诊断。</summary>
    private RoundResult ObserveWait(long channelId, bool scheduled, RoundAdmission.Waiting wait)
    {
        if (!scheduled || runtimeCache.RecordWait(channelId, wait.Reason))
        {
            AdminLog.SchedulerSkipped(logger, channelId, wait.Reason);
        }
        return new RoundResult(Error: wait.Error);
    }

    /// <summary>
    ///     首次调度前恢复运行现场。
    /// </summary>
    /// <remarks>
    ///     需要恢复两样东西：每个渠道的最近运行时间（用于计算下次到期）和非终态任务占用的
    ///     渠道互斥（防止重启后立即重复派发）。初始化失败时不置位，下一轮会重试。
    /// </remarks>
    private async Task EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _initializationLock.WaitAsync(cancellationToken);
        try
        {
            if (_initialized)
            {
                return;
            }

            var lastRuns = await tasks.GetLastRunTimesAsync(cancellationToken);
            runtimeCache.Reset(lastRuns);
            await roundGuard.RestoreFromTasksAsync(tasks, cancellationToken);
            _initialized = true;
        }
        finally
        {
            _initializationLock.Release();
        }
    }

    /// <summary>
    ///     在同一轮内模拟节点负载增量，尽量把多个渠道分散到不同节点。
    /// </summary>
    private static List<NodeSnapshot> ConsumeNodeCapacity(List<NodeSnapshot> nodes, Guid nodeId)
    {
        return nodes
            .Select(node => node.NodeId == nodeId
                ? node with { RunningTasks = node.RunningTasks + 1 }
                : node)
            .ToList();
    }
}
