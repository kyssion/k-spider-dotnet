using System.ComponentModel.DataAnnotations;

namespace KSpider.Admin.Scheduler;

/// <summary>
///     调度循环配置。
/// </summary>
public sealed class SchedulerOptions
{
    /// <summary>配置节名。</summary>
    public const string SectionName = "Admin:Scheduler";

    /// <summary>
    ///     调度循环周期（秒）。周期越短，到期判断越及时，但数据库查询更频繁。
    /// </summary>
    [Range(1, 3600)]
    public int TickSeconds { get; set; } = 5;

    /// <summary>
    ///     未指定渠道批量上限时使用的默认值。
    /// </summary>
    [Range(1, 100_000)]
    public int DefaultBatchLimit { get; set; } = 1000;

    internal const int DefaultCapacity = 4;

    /// <summary>限制同一节点已派发但尚未完成的任务数，避免在本地执行槽之外无限排队。</summary>
    [Range(1, 128)]
    public int MaxInFlightPerNode { get; set; } = DefaultCapacity;

    /// <summary>限制等待、执行和重派的总时间，避免单一渠道无限占用。</summary>
    [Range(1, 604800)]
    public int MaxRuntimeSeconds { get; set; } = 86400;
}
