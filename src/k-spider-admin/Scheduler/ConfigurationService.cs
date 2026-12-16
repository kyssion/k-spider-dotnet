using System.Text.Json;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;

namespace KSpider.Admin.Scheduler;

/// <summary>配置维护边界：与调度器共用解析规则，数据库负责并发下的最终约束。</summary>
public sealed class ConfigurationService(IChannelRepository channels)
{
    /// <summary>读取现有适配器，不在管理端动态创建抓取实现。</summary>
    public Task<IReadOnlyList<AdapterOption>> AdaptersAsync(CancellationToken cancellationToken) =>
        channels.ListAdaptersAsync(cancellationToken);

    /// <summary>禁止名称越过路径层级，父链检查在写事务内完成。</summary>
    public Task<WriteResult> SaveCategoryAsync(long? id, CategoryInput input, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Contains('/') ||
            input.Status is not ("active" or "disabled") || input.ParentId is <= 0)
        {
            return Task.FromResult(Invalid("请填写不含 / 的分类名称，并检查父级与状态"));
        }

        return channels.SaveCategoryAsync(id, input with { Name = input.Name.Trim() }, cancellationToken);
    }

    /// <summary>删除空分类，不级联删除任何渠道。</summary>
    public Task<WriteResult> DeleteCategoryAsync(long id, CancellationToken cancellationToken) =>
        channels.DeleteCategoryAsync(id, cancellationToken);

    /// <summary>只接受有效目录编码，兼容历史渠道保留原有未登记编码。</summary>
    public async Task<WriteResult> SaveChannelAsync(long? id, ChannelInput input, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(input.ChannelName) || input.CategoryId <= 0 ||
            string.IsNullOrWhiteSpace(input.SourceAdapter) || string.IsNullOrWhiteSpace(input.DetailAdapter) ||
            input.WriteMode is not ("overwrite" or "skip" or "append") || input.RetentionDays is <= 0 ||
            input.Status is not ("active" or "paused" or "retired") || (id is null && input.Status == "retired"))
        {
            return Invalid("请检查渠道名称、所属分类、适配器、写入模式、保留期与状态");
        }

        try
        {
            ChannelSchedule.Parse(input.ScheduleJson ?? "");
            using var extra = JsonDocument.Parse(input.ExtraJson ?? "");
            if (extra.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Invalid("扩展参数必须是 JSON 对象");
            }
        }
        catch (Exception exception) when (exception is JsonException or FormatException)
        {
            return Invalid("请检查调度间隔和扩展参数 JSON");
        }

        var previous = id is null ? null : await channels.GetAsync(id.Value, cancellationToken);
        if (id.HasValue && previous is null)
        {
            return new WriteResult(WriteStatus.NotFound);
        }

        var options = await channels.ListAdaptersAsync(cancellationToken);
        if ((input.SourceAdapter != previous?.SourceAdapter &&
             !options.Any(item => item.Type == "source" && item.Code == input.SourceAdapter)) ||
            (input.DetailAdapter != input.SourceAdapter && input.DetailAdapter != previous?.DetailAdapter &&
             !options.Any(item => item.Type == "detail" && item.Code == input.DetailAdapter)))
        {
            return Invalid("请选择已登记且类型匹配的适配器");
        }

        return await channels.SaveChannelAsync(id, input with { ChannelName = input.ChannelName.Trim() }, cancellationToken);
    }

    /// <summary>已有引用时由仓储返回冲突，供界面引导退役。</summary>
    public Task<WriteResult> DeleteChannelAsync(long id, CancellationToken cancellationToken) =>
        channels.DeleteChannelAsync(id, cancellationToken);

    private static WriteResult Invalid(string message) => new(WriteStatus.Invalid, Message: message);
}
