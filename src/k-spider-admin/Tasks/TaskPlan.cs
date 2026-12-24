using KSpider.Admin.Common.Json;

namespace KSpider.Admin.Tasks;

/// <summary>
///     调度器生成的一轮任务计划；节点在派发前由 NodeSelector 单独选择。
/// </summary>
/// <param name="ChannelId">渠道主键。</param>
/// <param name="TaskType">任务类型，如 channel_round。</param>
/// <param name="Detail">任务包内容；会序列化进 sys_task.task_detail。</param>
/// <param name="ChannelUpdatedAt">仅首次建单复核，重派不重新读取渠道。</param>
public sealed record TaskPlan(long ChannelId, string TaskType, TaskDetail Detail, DateTime? ChannelUpdatedAt = null)
{
    /// <summary>仅用于管理端建单锁内复核周期，不随执行快照派发。</summary>
    internal bool Scheduled { get; init; }

    /// <summary>
    ///     把任务包内容序列化为 JSONB 字符串。
    /// </summary>
    public string DetailJson()
    {
        return AdminJson.Serialize(Detail);
    }
}
