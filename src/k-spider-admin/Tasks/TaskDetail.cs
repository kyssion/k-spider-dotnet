using System.Text.Json;
using KSpider.Grpc.Execution;

namespace KSpider.Admin.Tasks;

/// <summary>
///     任务类型常量。
/// </summary>
public static class TaskTypes
{
    /// <summary>渠道轮任务；具体轮次类型放在 task_detail.round_type。</summary>
    public const string ChannelRound = "channel_round";
}

/// <summary>
///     渠道轮次类型常量。
/// </summary>
public static class RoundTypes
{
    /// <summary>列表轮。</summary>
    public const string List = "list";

    /// <summary>详情回填轮；admin 当前尚未生成。</summary>
    public const string Detail = "detail";
}

/// <summary>
///     sys_task.task_detail 的 admin 侧结构；序列化键名由 AdminJson 统一为 snake_case。
/// </summary>
/// <param name="ChannelId">渠道主键；必须与任务计划一致。</param>
/// <param name="RoundType">轮次类型：list / detail。</param>
/// <param name="BatchLimit">本轮批量上限，必须为正数。</param>
/// <param name="WindowStart">可选时间窗起点；列表轮通常为空。</param>
/// <param name="WindowEnd">可选时间窗终点；列表轮通常为空。</param>
/// <param name="Execution">派发时冻结的渠道参数，旧任务缺省。</param>
/// <param name="MaxRuntimeSeconds">整轮时限，重派不重置。历史任务可能没有此字段。</param>
public sealed record TaskDetail(
    long ChannelId,
    string RoundType,
    int BatchLimit,
    DateTimeOffset? WindowStart = null,
    DateTimeOffset? WindowEnd = null,
    ChannelExecution? Execution = null,
    int? MaxRuntimeSeconds = null)
{
    // 仅提取归属和期限，严禁用这些字段重建可派发任务。执行配置损坏不应丢失互斥。
    private sealed record Identity(long ChannelId, string? RoundType);

    internal static long ChannelOf(string json)
    {
        try
        {
            // 轮次和执行参数可能独立损坏，仍需按可核对的渠道号恢复和释放互斥。
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("channel_id", out var channel) &&
                channel.ValueKind == JsonValueKind.Number && channel.TryGetInt64(out var id) ? id : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    internal static TaskExtraView? ReadDispatchIdentity(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<TaskExtraView>(json, ChannelExecution.Json) is { FailCount: >= 0 } extra
                && !string.IsNullOrWhiteSpace(extra.DispatchToken) ? extra : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static int? VerifiedLimit(string json)
    {
        try
        {
            if (JsonSerializer.Deserialize<Identity>(json, ChannelExecution.Json) is not { ChannelId: > 0, RoundType: RoundTypes.List })
            {
                return null;
            }
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("max_runtime_seconds", out var value))
            {
                return 86400;
            }
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var seconds) && seconds is > 0 and <= 604800
                ? seconds : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>重派只读取建单时的任务包。显式空快照或无效快照不能降级为无能力限制的旧任务。</summary>
    internal static TaskDetail? ReadForDispatch(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var detail = document.RootElement.Deserialize<TaskDetail>(ChannelExecution.Json);
            if (detail is not { ChannelId: > 0, RoundType: RoundTypes.List, BatchLimit: > 0 } ||
                detail.MaxRuntimeSeconds is <= 0 or > 604800 ||
                (detail.MaxRuntimeSeconds is null && document.RootElement.TryGetProperty("max_runtime_seconds", out _)) ||
                (detail.Execution is null && document.RootElement.TryGetProperty("execution", out _)) ||
                (detail.Execution?.Crawl?.BatchLimit is int limit && limit != detail.BatchLimit))
            {
                return null;
            }
            detail.Execution?.Validate();
            return detail;
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return null;
        }
    }
}
