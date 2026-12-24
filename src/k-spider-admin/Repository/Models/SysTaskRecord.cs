namespace KSpider.Admin.Repository.Models;

/// <summary>
///     sys_task 行快照。
/// </summary>
/// <param name="Id">任务主键。</param>
/// <param name="NodeId">执行节点 uuid。</param>
/// <param name="TaskType">任务类型。</param>
/// <param name="TaskDetailJson">task_detail JSON 文本。</param>
/// <param name="Status">任务状态文本。</param>
/// <param name="ExtraJson">extra JSON 文本。</param>
/// <param name="CreateTime">创建时间。</param>
/// <param name="UpdateTime">更新时间；对账判据。</param>
public sealed record SysTaskRecord(
    long Id,
    Guid NodeId,
    string TaskType,
    string TaskDetailJson,
    string Status,
    string ExtraJson,
    DateTime CreateTime,
    DateTime UpdateTime)
{
    // 只在对账扫描时读取。决策与落库之间可能有人切换渠道状态，写入端还须取得渠道锁。
    internal string? ChannelStatus { get; init; }
}

/// <summary>
///     任务插入参数。
/// </summary>
/// <param name="NodeId">目标节点。</param>
/// <param name="TaskType">任务类型。</param>
/// <param name="TaskDetailJson">任务包 JSON。</param>
/// <param name="Status">初始状态，应为 pushing。</param>
/// <param name="ExtraJson">初始 extra JSON。</param>
/// <param name="RequiredChannelId">调度新建时保护来源渠道，其他任务无需渠道外键。</param>
/// <param name="RequiredChannelUpdateTime">仅接受选点时所见的渠道版本。</param>
public sealed record SysTaskInsert(
    Guid NodeId,
    string TaskType,
    string TaskDetailJson,
    string Status,
    string ExtraJson,
    long? RequiredChannelId = null,
    DateTime? RequiredChannelUpdateTime = null)
{
    /// <summary>自动建单须复核计划，手动建单只复核渠道与在途任务。</summary>
    internal bool Scheduled { get; init; }
}

/// <summary>
///     任务查询条件。
/// </summary>
/// <param name="Page">页码，从 1 开始。</param>
/// <param name="PageSize">每页数量，仓储会钳制到 1–100。</param>
/// <param name="Status">可选状态筛选。</param>
/// <param name="NodeId">可选节点筛选。</param>
public sealed record TaskQuery(int Page, int PageSize, string? Status = null, Guid? NodeId = null);
