namespace KSpider.Admin.Repository.Models;

/// <summary>分类表单；路径由仓储根据已锁定的分类树计算。</summary>
/// <param name="ParentId">父分类，空值表示根。</param>
/// <param name="Name">本级名称。</param>
/// <param name="SortNo">同级排序。</param>
/// <param name="Status">分类标记，不传播到渠道。</param>
public sealed record CategoryInput(long? ParentId, string Name, int SortNo, string Status);

/// <summary>渠道完整配置；禁止客户端覆盖标识、时间和历史资源快照。</summary>
/// <param name="CategoryId">直属分类。</param>
/// <param name="ChannelName">同分类下的唯一名称。</param>
/// <param name="SourceAdapter">列表适配器编码。</param>
/// <param name="DetailAdapter">详情适配器编码，列表即全文时可与列表同码。</param>
/// <param name="WriteMode">写入模式。</param>
/// <param name="RetentionDays">保留期，空值表示永久。</param>
/// <param name="Status">渠道生命周期状态。</param>
/// <param name="ScheduleJson">沿用调度器解析规则。</param>
/// <param name="ExtraJson">扩展参数原文，避免大整数经过前端转换。</param>
/// <param name="ExpectedUpdateTime">编辑时原样携带读取版本，省略时兼容旧客户端。</param>
public sealed record ChannelInput(
    long CategoryId, string ChannelName, string SourceAdapter, string DetailAdapter,
    string WriteMode, int? RetentionDays, string Status, string ScheduleJson, string ExtraJson,
    DateTimeOffset? ExpectedUpdateTime = null);

/// <summary>使用已登记的适配器构建选项，不推测源站实现。</summary>
/// <param name="Code">适配器编码。</param>
/// <param name="Name">显示名。</param>
/// <param name="Type">列表或详情类型。</param>
/// <param name="Description">用途及渠道参数说明。</param>
public sealed record AdapterOption(string Code, string Name, string Type, string? Description = null);

/// <summary>目录仅关联渠道标识、名称与引用角色，不读取渠道参数或原始载荷。</summary>
public sealed record AdapterCatalogRow(
    string Code, string Name, string Type, string ParserCode, string? Description, DateTime UpdateTime,
    long? ChannelId, string? ChannelName, bool AsSource, bool AsDetail);

/// <summary>区分目标消失、关联冲突和成功写入，数据库故障另走异常边界。</summary>
public enum WriteStatus
{
    /// <summary>写入成功。</summary>
    Applied,
    /// <summary>目标记录不存在。</summary>
    NotFound,
    /// <summary>输入无效。</summary>
    Invalid,
    /// <summary>状态或引用不允许操作。</summary>
    Conflict,
}

/// <summary>配置写入结果；不包含敏感参数或数据库错误。</summary>
/// <param name="Status">操作结果。</param>
/// <param name="Id">成功时的目标主键。</param>
/// <param name="Message">可展示的业务提示。</param>
public sealed record WriteResult(WriteStatus Status, long? Id = null, string? Message = null)
{
    /// <summary>统一构造引用或唯一性冲突。</summary>
    public static WriteResult Conflict(string message) => new(WriteStatus.Conflict, Message: message);
}
