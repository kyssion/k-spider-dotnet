namespace KSpider.Admin.Tasks;

/// <summary>在注册、断流和心跳判死之间串行更新同一节点的连接与数据库镜像。</summary>
public sealed class NodeLifecycle
{
    // 固定分桶，避免为已下线的节点永久保留锁。
    private readonly SemaphoreSlim[] _locks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    internal SemaphoreSlim For(Guid nodeId) => _locks[nodeId.GetHashCode() & 63];
}
