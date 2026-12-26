using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;

namespace KSpider.Admin.Api.Queries;

/// <summary>组合持久目录与当前流上报的能力，只供展示，不参与节点选择。</summary>
public sealed class AdapterCatalogQueryService(IChannelRepository channels, INodeDirectory directory, NodeSelector selector)
{
    /// <summary>只读取一次内存花名册，防止在同一个响应中混入不同连接世代的能力。</summary>
    public async Task<AdapterCatalogView> GetAsync(CancellationToken cancellationToken)
    {
        var rows = await channels.ListAdapterCatalogAsync(cancellationToken);
        var online = directory.GetOnlineNodes(NodeTypes.Crawler);
        var reporting = online.Where(node => node.AdapterCodes is not null).OrderBy(node => node.NodeId).ToArray();
        var support = reporting.SelectMany(node => node.AdapterCodes!.Select(code => (code, node.NodeId)))
            .ToLookup(item => item.code, item => item.NodeId, StringComparer.Ordinal);

        var items = rows.GroupBy(row => row.Code, StringComparer.Ordinal).Select(group =>
        {
            var adapter = group.First();
            var references = group.Where(row => row.ChannelId.HasValue)
                .Select(row => new AdapterChannel(row.ChannelId!.Value, row.ChannelName!, row.AsSource, row.AsDetail))
                .ToArray();
            return new AdapterCatalogItem(adapter.Code, adapter.Name, adapter.Type, adapter.ParserCode,
                adapter.Description, adapter.UpdateTime, references, support[group.Key].ToArray());
        }).ToList();
        var nodes = reporting.Select(node => new ExecutionNode(node.NodeId, node.ExecutionVersion,
            node.AllowedHosts?.Order(StringComparer.Ordinal).ToArray() ?? [])).ToArray();
        return new AdapterCatalogView(online.Count, reporting.Length, items, nodes)
        {
            NodeLoads = online.OrderBy(node => node.NodeId)
                .Select(node => new NodeLoad(node.NodeId, node.RunningTasks, selector.Capacity, node.LastSeen)).ToArray(),
        };
    }
}
