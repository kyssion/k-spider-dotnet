namespace KSpider.Admin.Tasks.Abstractions;

/// <summary>
///     一次探测结果。
/// </summary>
/// <param name="Alive">目标节点是否确认仍持有任务。</param>
/// <param name="NotHeld">仅匹配的明确否定应答置位。断线和无应答不能证明节点没有执行。</param>
public readonly record struct ProbeResult(bool Alive, bool NotHeld = false);

/// <summary>
///     对账探测抽象；Grpc 实现负责 request_id 关联与应答唤醒。
/// </summary>
public interface IProbeService
{
    /// <summary>
    ///     对任务所在节点执行一次探测。
    /// </summary>
    /// <param name="nodeId">目标节点。</param>
    /// <param name="taskId">待探测任务。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<ProbeResult> ProbeAsync(Guid nodeId, long taskId, CancellationToken cancellationToken);
}
