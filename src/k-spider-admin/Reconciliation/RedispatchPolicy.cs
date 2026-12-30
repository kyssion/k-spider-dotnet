using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;

namespace KSpider.Admin.Reconciliation;

/// <summary>判死可能早于冷却期结束。只有整轮探测都明确否认时，才有任务无人持有的证据。</summary>
internal enum ReconciliationTrigger
{
    NodeOffline,
    Inactive,
    ConfirmedNotHeld,
}

/// <summary>根据任务快照和在线节点做判断，不占用渠道、不修改代次。最终写入仍由仓储在锁后复核。</summary>
internal static class RedispatchPolicy
{
    // 只有重派计划需要完整任务包和候选集。保留、异常和放弃都不能进入下发流程。
    internal abstract record Decision;
    internal sealed record Keep : Decision;
    internal sealed record Invalid(string Field) : Decision;
    internal sealed record Abandon(string Reason) : Decision;
    internal sealed record NoNode(long ChannelId) : Decision;
    internal sealed record Retry(TaskDetail Detail, NodeSnapshot Selected, IReadOnlyList<NodeSnapshot> Candidates,
        NodeSnapshot? Fallback) : Decision;

    /// <summary>到期优先于探测和渠道状态。损坏的执行参数不影响可独立核对的期限与代次。</summary>
    internal static bool Expired(SysTaskRecord task, DateTime now) =>
        task.TaskType == TaskTypes.ChannelRound && task.NodeId != Guid.Empty &&
        TaskDetail.ReadDispatchIdentity(task.ExtraJson) is not null && TaskDetail.VerifiedLimit(task.TaskDetailJson) is int seconds &&
        (now - task.CreateTime).TotalSeconds >= seconds;

    /// <summary>同一触发原因贯穿选点、日志和写入时再次发现失败次数超限的分支。</summary>
    internal static string Reason(ReconciliationTrigger trigger) =>
        trigger == ReconciliationTrigger.NodeOffline ? "节点判死" : "任务超时或节点不可达";

    /// <summary>先确认任务归属和代次，再判断渠道状态与失败次数。需要接手时才读取在线节点。</summary>
    internal static Decision Evaluate(SysTaskRecord task, ReconciliationTrigger trigger, int maxFailCount,
        INodeDirectory nodes, NodeSelector selector)
    {
        if (!AdminTaskStatusExtensions.TryParse(task.Status, out var status) || status.IsTerminal())
        {
            return new Keep();
        }

        var detail = TaskDetail.ReadForDispatch(task.TaskDetailJson);
        if (detail is not { RoundType: RoundTypes.List } || task.TaskType != TaskTypes.ChannelRound)
        {
            return new Invalid("task_detail");
        }
        var extra = TaskDetail.ReadDispatchIdentity(task.ExtraJson);
        if (extra is null || task.NodeId == Guid.Empty)
        {
            return new Invalid("extra");
        }

        // 暂停保留原轮次。退役只能在已失败或确认无人持有时提前结束，单凭判死不能放弃。
        var failed = status is AdminTaskStatus.PushFailed or AdminTaskStatus.RunFailed;
        if (task.ChannelStatus == "paused")
        {
            return new Keep();
        }
        if (task.ChannelStatus == "retired")
        {
            return failed || trigger == ReconciliationTrigger.ConfirmedNotHeld
                ? new Abandon("渠道已退役，任务已失败或确认无人持有")
                : new Keep();
        }
        if (extra.FailCount >= maxFailCount)
        {
            return new Abandon(Reason(trigger));
        }

        // 仅常规扫描已过冷却期，且有明确失败记录，才可让原节点再次执行。
        AdminTaskStatus? originalFailure = failed && trigger != ReconciliationTrigger.NodeOffline ? status : null;
        return SelectTarget(task, detail, trigger, originalFailure, nodes, selector);
    }

    /// <summary>优先换点。列表冷却时，跳过模式可由原节点最后尝试异域回填。</summary>
    private static Decision SelectTarget(SysTaskRecord task, TaskDetail detail, ReconciliationTrigger trigger,
        AdminTaskStatus? originalFailure, INodeDirectory nodes, NodeSelector selector)
    {
        var candidates = nodes.GetOnlineNodes(NodeTypes.Crawler)
            .Where(node => node.NodeId != task.NodeId)
            .ToList();
        var selected = selector.Select(candidates, detail.Execution);
        NodeSnapshot? fallback = null;
        if (originalFailure.HasValue && nodes.TryGet(task.NodeId, out var previous) && previous.NodeType == NodeTypes.Crawler)
        {
            var original = selector.Select([previous], detail.Execution);
            if (selected is null)
            {
                selected = original;
            }
            else if (originalFailure == AdminTaskStatus.RunFailed && detail.Execution?.WriteMode == "skip")
            {
                fallback = original;
            }
        }
        if (selected is not null)
        {
            return new Retry(detail, selected, candidates, fallback);
        }

        // 满载仅表示暂时无空位。确认无人持有且没有其他兼容节点才可提前终结。
        return trigger == ReconciliationTrigger.ConfirmedNotHeld && !candidates.Any(n => n.CanExecute(detail.Execution))
            ? new Abandon("节点连续确认未持有且无其他兼容节点")
            : new NoNode(detail.ChannelId);
    }
}
