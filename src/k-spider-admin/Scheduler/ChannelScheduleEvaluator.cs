namespace KSpider.Admin.Scheduler;

/// <summary>
///     判断渠道本轮是否到期。
/// </summary>
public sealed class ChannelScheduleEvaluator
{
    /// <summary>
    ///     判断是否到期。
    /// </summary>
    /// <param name="schedule">渠道调度配置。</param>
    /// <param name="now">当前时间。</param>
    /// <param name="lastRunAt">最近一次任务创建时间；无历史时为 null。</param>
    /// <param name="changedAt">日历规则不追溯本次渠道配置生效之前的分钟。</param>
    /// <returns>到期返回 true。</returns>
    public bool IsDue(ChannelSchedule schedule, DateTimeOffset now, DateTimeOffset? lastRunAt, DateTimeOffset? changedAt = null)
    {
        if (!schedule.Enabled)
        {
            return false;
        }

        if (schedule.Calendar is { } calendar)
        {
            return calendar.IsDue(now, lastRunAt, changedAt);
        }
        return lastRunAt is null || now >= lastRunAt.Value.AddSeconds(schedule.IntervalSeconds);
    }
}
