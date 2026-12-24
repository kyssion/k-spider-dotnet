using KSpider.Grpc.Execution;

namespace KSpider.Admin.Tasks.Abstractions;

/// <summary>
///     admin 内存中的节点快照；心跳与在跑任务数不写库。
/// </summary>
/// <param name="NodeId">节点标识。</param>
/// <param name="NodeType">节点类型：crawler / process。</param>
/// <param name="RunningTasks">节点自报的在跑任务数；用于容量预筛和负载均衡。</param>
/// <param name="LastSeen">最后心跳时间；用于心跳超时判死。</param>
/// <param name="AdapterCodes">连接上报的适配器，缺省时不能领取新任务。</param>
/// <param name="ExecutionVersion">任务快照版本，旧节点为零。</param>
/// <param name="AllowedHosts">按部署允许的精确域名集合。</param>
public sealed record NodeSnapshot(
    Guid NodeId,
    string NodeType,
    int RunningTasks,
    DateTimeOffset LastSeen,
    IReadOnlySet<string>? AdapterCodes = null,
    uint ExecutionVersion = 0,
    IReadOnlySet<string>? AllowedHosts = null)
{
    /// <summary>选点和实际下行使用同一判断，避免重连期间新连接继承旧能力。</summary>
    public bool CanExecute(ChannelExecution? execution) =>
        NodeType == NodeTypes.Crawler && (execution is null ||
            (ExecutionVersion == execution.Version && AdapterCodes?.Contains(execution.SourceAdapter) == true &&
             AdapterCodes.Contains(execution.DetailAdapter) && execution.AllowsHosts(AllowedHosts)));
}
