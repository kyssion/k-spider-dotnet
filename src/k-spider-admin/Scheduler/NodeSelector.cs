using KSpider.Grpc.Execution;
using KSpider.Admin.Tasks.Abstractions;

namespace KSpider.Admin.Scheduler;

/// <summary>
///     从满足执行版本、适配器和目标域名的在线节点中选负载最小者。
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
        return nodes
            .Where(node => node.CanExecute(execution))
            .OrderByDescending(node => waiting.Any(w => w.Length == 3 &&
                node.AdapterCodes?.Contains(w[0]) == true && node.AdapterCodes.Contains(w[1]) &&
                (w[2] == "" || node.AllowedHosts?.Contains(w[2]) == true)))
            .ThenBy(node => node.RunningTasks)
            .ThenBy(node => node.NodeId)
            .FirstOrDefault();
    }
}
