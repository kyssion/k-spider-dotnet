using KSpider.Grpc.Execution;
using KSpider.Admin.Tasks.Abstractions;

namespace KSpider.Admin.Scheduler;

/// <summary>
///     先筛选满足当前执行要求的在线节点，再按历史待办、负载与编号选点。
/// </summary>
/// <remarks>
///     device / ip / 端口明确不参与调度；同负载时按 node_id 排序保证结果稳定、可测试。
/// </remarks>
public sealed class NodeSelector
{
    /// <summary>
    ///     选择执行节点。
    /// </summary>
    /// <param name="nodes">候选节点快照。</param>
    /// <param name="execution">只允许无快照的旧任务按原负载策略选点。</param>
    /// <returns>选中的节点；没有 crawler 节点时返回 null。</returns>
    public NodeSnapshot? Select(IReadOnlyList<NodeSnapshot> nodes, ChannelExecution? execution = null)
    {
        return Select(nodes, execution, []);
    }

    // 历史回填只偏好同时具备两套能力的在线节点。没有交集时继续处理当前来源。
    internal static NodeSnapshot? Select(IReadOnlyList<NodeSnapshot> nodes, ChannelExecution? execution, string[][] waiting)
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
            .Where(node => node.CanExecute(execution))
            .OrderBy(Rank)
            .ThenBy(node => node.RunningTasks)
            .ThenBy(node => node.NodeId)
            .FirstOrDefault();
    }
}
