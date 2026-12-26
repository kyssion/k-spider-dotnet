using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Grpc.Execution;
using Microsoft.Extensions.Options;

namespace KSpider.Admin.Scheduler;

/// <summary>
///     先筛选满足当前执行要求的在线节点，再按历史待办、负载与编号选点。
/// </summary>
/// <remarks>
///     device / ip / 端口明确不参与调度；同负载时按 node_id 排序保证结果稳定、可测试。
/// </remarks>
public sealed class NodeSelector(IOptions<SchedulerOptions>? options = null)
{
    // 心跳可能滞后，预筛仅减少无效竞争。最终上限由持久化事务复核。
    internal int Capacity { get; } = (options?.Value ?? new SchedulerOptions()).MaxInFlightPerNode;

    /// <summary>
    ///     选择执行节点。
    /// </summary>
    /// <param name="nodes">候选节点快照。</param>
    /// <param name="execution">只允许无快照的旧任务按原负载策略选点。</param>
    /// <returns>选中的节点；没有兼容且未满载的 crawler 节点时返回 null。</returns>
    public NodeSnapshot? Select(IReadOnlyList<NodeSnapshot> nodes, ChannelExecution? execution = null)
    {
        return Select(nodes, execution, [], Capacity);
    }

    /// <summary>心跳尚未反映已派任务时，允许另选节点。仅当原任务完全未变且数据库确认未写入时才可换点。</summary>
    internal async Task<(NodeSnapshot Node, TaskTransitionResult Result)> AssignRetryAsync(
        SysTaskRecord task, ChannelExecution? execution, NodeSnapshot first, IReadOnlyList<NodeSnapshot> candidates,
        Func<Guid, Task<TaskTransitionResult>> assign, NodeSnapshot? fallback = null)
    {
        var node = first;
        var result = await assign(node.NodeId);
        // ChannelStatus 是对账扫描附加值，按编号复查时并不返回。每次尝试仍由渠道锁复核实时状态。
        while (result.Outcome == TaskTransitionOutcome.Conflict && result.Task == (task with { ChannelStatus = null }))
        {
            candidates = candidates.Where(n => n.NodeId != node.NodeId).ToList();
            if (Select(candidates, execution) is not { } alternative)
            {
                // 其他节点可能只支持本轮列表，最后再给能回填异域详情的原节点一次机会。
                if (fallback is null || fallback.NodeId == node.NodeId)
                {
                    break;
                }
                alternative = fallback;
                fallback = null;
            }
            node = alternative;
            result = await assign(node.NodeId);
        }
        return (node, result);
    }

    // 历史回填只偏好同时具备两套能力的在线节点。没有交集时继续处理当前来源。
    internal static NodeSnapshot? Select(IReadOnlyList<NodeSnapshot> nodes, ChannelExecution? execution, string[][] waiting, int capacity = SchedulerOptions.DefaultCapacity)
    {
        // 仓储按最早可领取项排列。单纯判断有无交集会让同负载的小编号节点长期优先。
        int Rank(NodeSnapshot node)
        {
            var rank = Array.FindIndex(waiting, w => w.Length == 3 &&
                node.AdapterCodes?.Contains(w[0]) == true && node.AdapterCodes.Contains(w[1]) &&
                (w[2] == "" || node.AllowedHosts?.Contains(w[2]) == true));
            return rank < 0 ? int.MaxValue : rank;
        }

        return nodes
            .Where(node => node.RunningTasks < capacity && node.CanExecute(execution))
            .OrderBy(Rank)
            .ThenBy(node => node.RunningTasks)
            .ThenBy(node => node.NodeId)
            .FirstOrDefault();
    }
}
