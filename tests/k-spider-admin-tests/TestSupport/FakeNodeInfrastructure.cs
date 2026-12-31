using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;

namespace KSpider.Admin.Tests.TestSupport;

internal sealed class FakeNodeDispatcher : INodeDispatcher
{
    public List<DispatchRequest> Dispatches { get; } = [];

    public List<CancelRequest> Cancels { get; } = [];

    // 同一任务可能已换节点，验证取消时必须同时核对下行目的地与令牌。
    public List<Guid> CancelNodes { get; } = [];

    public bool DispatchResult { get; set; } = true;

    /// <summary>下行已收到原包、调用方尚未回写时，可让另一连接先完成状态变化。</summary>
    internal Func<Guid, DispatchRequest, CancellationToken, Task>? BeforeDispatchReturns { get; set; }

    public bool CancelResult { get; set; } = true;

    /// <inheritdoc />
    public async Task<bool> DispatchAsync(
        Guid nodeId,
        DispatchRequest request,
        CancellationToken cancellationToken)
    {
        Dispatches.Add(request);
        if (BeforeDispatchReturns is { } beforeReturn)
        {
            await beforeReturn(nodeId, request, cancellationToken);
        }
        return DispatchResult;
    }

    public Task<bool> CancelAsync(
        Guid nodeId,
        CancelRequest request,
        CancellationToken cancellationToken)
    {
        CancelNodes.Add(nodeId);
        Cancels.Add(request);
        return Task.FromResult(CancelResult);
    }

    public Task<bool> ProbeAsync(
        Guid nodeId,
        string requestId,
        long taskId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(true);
    }
}

internal sealed class FakeProbeService : IProbeService
{
    public bool Alive { get; set; } = true;

    public Task<ProbeResult> ProbeAsync(
        Guid nodeId,
        long taskId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(new ProbeResult(Alive));
    }
}

internal sealed class FakeNodeDirectory : INodeDirectory
{
    private readonly Dictionary<Guid, NodeSnapshot> _nodes = new();
    private int _lookups;

    // 区分扫描候选节点与按编号复核目标，便于检查重派是否读取了不需要的能力。
    internal int Lookups => Volatile.Read(ref _lookups);

    public void Add(NodeSnapshot node)
    {
        _nodes[node.NodeId] = node;
    }

    public IReadOnlyList<NodeSnapshot> GetOnlineNodes(string nodeType)
    {
        return _nodes.Values
            .Where(node => node.NodeType == nodeType)
            .ToList();
    }

    public bool TryGet(Guid nodeId, out NodeSnapshot snapshot)
    {
        Interlocked.Increment(ref _lookups);
        return _nodes.TryGetValue(nodeId, out snapshot!);
    }

    public void MarkOffline(Guid nodeId)
    {
        _nodes.Remove(nodeId);
    }
}

internal sealed class RecordingTerminalObserver : ITaskTerminalObserver
{
    public List<(long TaskId, long ChannelId)> Notifications { get; } = [];

    public ValueTask OnTaskTerminalAsync(long taskId, long channelId, CancellationToken cancellationToken)
    {
        Notifications.Add((taskId, channelId));
        return ValueTask.CompletedTask;
    }
}
