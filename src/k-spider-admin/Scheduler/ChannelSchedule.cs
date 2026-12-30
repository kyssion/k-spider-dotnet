using KSpider.Admin.Common.Scheduling;

namespace KSpider.Admin.Scheduler;

/// <summary>间隔和日历互斥。关闭的规则仍须合法，防止重新启用时才暴露错误。</summary>
/// <param name="Enabled">调度独立于渠道的启停状态。</param>
/// <param name="IntervalSeconds">固定间隔秒数。日历模式或未配置时为零。</param>
public sealed record ChannelSchedule(bool Enabled, int IntervalSeconds)
{
    internal CalendarSchedule? Calendar { get; init; }

    // 保留原有构造与 with 语义，修改启用状态或间隔后始终按当前值判断。
    internal ScheduleRule Rule => new(Enabled, IntervalSeconds, Calendar);

    /// <summary>保存配置与后台调度共用严格解析入口，兼容历史空对象。</summary>
    /// <param name="json">渠道调度对象，未知或重复配置必须拒绝。</param>
    /// <returns>已校验且可直接用于到期判定的规则。</returns>
    /// <exception cref="FormatException">配置语法、范围或模式组合无效。</exception>
    public static ChannelSchedule Parse(string json)
    {
        var rule = ScheduleRule.Parse(json);
        return new ChannelSchedule(rule.Enabled, rule.IntervalSeconds) { Calendar = rule.Calendar };
    }
}
