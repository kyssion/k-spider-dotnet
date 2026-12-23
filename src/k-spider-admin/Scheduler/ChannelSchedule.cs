using System.Text.Json;
using System.Text.Json.Serialization;

namespace KSpider.Admin.Scheduler;

/// <summary>间隔和日历互斥。关闭的规则仍须合法，防止重新启用时才暴露错误。</summary>
/// <param name="Enabled">调度独立于渠道的启停状态。</param>
/// <param name="IntervalSeconds">固定间隔秒数。日历模式或未配置时为零。</param>
public sealed record ChannelSchedule(bool Enabled, int IntervalSeconds)
{
    internal CalendarSchedule? Calendar { get; init; }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Config(bool Enabled = false, int? IntervalSeconds = null, string? Cron = null, string? Timezone = null);

    /// <summary>保存配置与后台调度共用严格解析入口，兼容历史空对象。</summary>
    /// <param name="json">渠道调度对象，未知或重复配置必须拒绝。</param>
    /// <returns>已校验且可直接用于到期判定的规则。</returns>
    /// <exception cref="FormatException">配置语法、范围或模式组合无效。</exception>
    public static ChannelSchedule Parse(string json)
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
                return new ChannelSchedule(value.Enabled, 0) { Calendar = new CalendarSchedule(value.Cron, value.Timezone) };
            }
            if (value.Cron is not null || value.Timezone is not null || value.IntervalSeconds is <= 0 ||
                value.Enabled && !value.IntervalSeconds.HasValue)
            {
                throw new FormatException("请提供正整数间隔，或同时指定 cron 和时区，两种模式不可混用");
            }
            return new ChannelSchedule(value.Enabled, value.IntervalSeconds ?? 0);
        }
        catch (JsonException ex)
        {
            throw new FormatException("调度参数重复、无法识别或类型错误", ex);
        }
    }
}
