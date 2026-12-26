namespace KSpider.Admin.Api.Contracts;

/// <summary>一次目录读取对应同一批在线节点快照。允许在线但未上报能力的旧版节点。</summary>
public sealed record AdapterCatalogView(int OnlineCount, int ReportedCount, IReadOnlyList<AdapterCatalogItem> Items,
    IReadOnlyList<ExecutionNode> ExecutionNodes)
{
    /// <summary>所有在线采集连接，包括未上报执行能力的连接。</summary>
    public IReadOnlyList<NodeLoad> NodeLoads { get; init; } = [];
}

/// <summary>最近一次自报与调度上限并列展示，不能用差值判断是否可派发。</summary>
public sealed record NodeLoad(Guid NodeId, int RunningTasks, int MaxInFlight, DateTimeOffset LastSeen);

/// <summary>供渠道编辑时核对同一台机器是否能处理列表和详情。</summary>
public sealed record ExecutionNode(Guid NodeId, uint ExecutionVersion, IReadOnlyList<string> AllowedHosts);

/// <summary>持久目录和实时支持节点分开表达；无节点时仍能核对历史引用。</summary>
public sealed record AdapterCatalogItem(
    string Code, string Name, string Type, string ParserCode, string? Description, DateTime UpdateTime,
    IReadOnlyList<AdapterChannel> Channels, IReadOnlyList<Guid> SupportingNodeIds);

/// <summary>同一个渠道可以同时使用该实现读取列表和详情。</summary>
public sealed record AdapterChannel(long Id, string ChannelName, bool AsSource, bool AsDetail);
