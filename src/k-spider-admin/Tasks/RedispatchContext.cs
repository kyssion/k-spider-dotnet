using KSpider.Admin.Tasks.Abstractions;
using KSpider.Grpc.Execution;

namespace KSpider.Admin.Tasks;

/// <summary>锁前只解读不可变的任务包。重派不借用渠道现配置，节点重连也不能改变列表主机。</summary>
internal sealed record RedispatchContext(long ChannelId, string? ListHost, ChannelExecution? Backfill)
{
    /// <summary>仅自动重派执行失败的任务时核对列表主机。没有可靠快照的旧包仍按原渠道归属判断。</summary>
    internal static RedispatchContext Read(string detailJson, string status, bool manual)
    {
        var channelId = TaskDetail.ChannelOf(detailJson);
        if (channelId <= 0 || manual || status != AdminTaskStatus.RunFailed.ToDbValue() ||
            TaskDetail.ReadForDispatch(detailJson)?.Execution is not { } execution)
        {
            return new(channelId, null, null);
        }

        var host = execution.Crawl?.Page(1).Host ??
            (execution.SourceAdapter == "stats.zxfb.list" ? ChannelExecution.StatsHost : null);
        // 覆盖和追加也要服从冷却，只有追新能在列表受阻期间利用异域历史详情。
        return new(channelId, host, host is not null && execution.WriteMode == "skip" ? execution : null);
    }
}

/// <summary>仓储只需读取一个目标节点的回填能力。目录的枚举、连接管理及选点仍由调度与对账负责。</summary>
internal sealed class RetryNodeCapabilities(INodeDirectory nodes)
{
    /// <summary>只读一次当前内存快照。冻结任务所需能力与历史详情的实际域名、适配器必须来自同一连接。</summary>
    internal (string[] Hosts, string[] Codes)? Read(Guid nodeId, RedispatchContext retry)
    {
        if (retry.Backfill is not { } execution || !nodes.TryGet(nodeId, out var node) || !node.CanExecute(execution))
        {
            return null;
        }
        return (node.AllowedHosts?.Select(host => host.ToLowerInvariant()).ToArray() ?? [],
            node.AdapterCodes?.ToArray() ?? []);
    }
}
