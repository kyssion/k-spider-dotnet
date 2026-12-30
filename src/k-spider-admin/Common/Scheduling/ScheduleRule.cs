using System.Text.Json;
using System.Text.Json.Serialization;

namespace KSpider.Admin.Common.Scheduling;

/// <summary>调度、锁后建单与巡检共享的计划规则。时间由调用方提供，规则不读取时钟、缓存或仓储。</summary>
internal readonly record struct ScheduleRule(bool Enabled, int IntervalSeconds, CalendarSchedule? Calendar = null)
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Config(bool Enabled = false, int? IntervalSeconds = null, string? Cron = null, string? Timezone = null);

    /// <summary>保存配置与后台调度共用严格解析入口，兼容历史空对象。</summary>
    /// <param name="json">渠道调度对象，未知或重复配置必须拒绝。</param>
    /// <returns>已校验且可直接用于到期判定的规则。</returns>
    /// <exception cref="FormatException">配置语法、范围或模式组合无效。</exception>
    internal static ScheduleRule Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.Null))
            {
                throw new FormatException("调度必须是无空值的 JSON 对象");
            }
            var value = root.Deserialize<Config>(KSpider.Grpc.Execution.ChannelExecution.Json)!;
            if (value.Cron is not null && value.Timezone is not null && value.IntervalSeconds is null)
            {
                return new ScheduleRule(value.Enabled, 0, new CalendarSchedule(value.Cron, value.Timezone));
            }
            if (value.Cron is not null || value.Timezone is not null || value.IntervalSeconds is <= 0 ||
                value.Enabled && !value.IntervalSeconds.HasValue)
            {
                throw new FormatException("请提供正整数间隔，或同时指定 cron 和时区，两种模式不可混用");
            }
            return new ScheduleRule(value.Enabled, value.IntervalSeconds ?? 0);
        }
        catch (JsonException ex)
        {
            throw new FormatException("调度参数重复、无法识别或类型错误", ex);
        }
    }

    /// <summary>日历按配置生效分钟限制补跑范围。固定间隔仅依据最近一次执行或产出。</summary>
    internal bool IsDue(DateTimeOffset now, DateTimeOffset? lastRunAt, DateTimeOffset? changedAt = null)
    {
        if (!Enabled)
        {
            return false;
        }

        if (Calendar is { } calendar)
        {
            return calendar.IsDue(now, lastRunAt, changedAt);
        }
        return lastRunAt is null || now >= lastRunAt.Value.AddSeconds(IntervalSeconds);
    }
}
