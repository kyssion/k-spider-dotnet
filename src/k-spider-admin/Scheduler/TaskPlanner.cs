using KSpider.Grpc.Execution;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using Microsoft.Extensions.Options;

namespace KSpider.Admin.Scheduler;

/// <summary>
///     把渠道配置转换为任务计划。
/// </summary>
/// <remarks>
///     当前只生成列表轮，详情由 crawler 在轮内回填，文章加工独立运行。
///     仅冻结执行所需参数，避免把渠道的其他扩展分发给节点。
/// </remarks>
/// <param name="options">调度配置。</param>
public sealed class TaskPlanner(IOptions<SchedulerOptions> options)
{
    private readonly SchedulerOptions _options = options.Value;

    /// <summary>
    ///     创建列表轮任务计划。
    /// </summary>
    /// <param name="channel">已启用的渠道记录。</param>
    /// <returns>可直接交给 admin 任务生命周期创建的任务计划。</returns>
    public TaskPlan CreateListRound(ChannelRecord channel)
    {
        var execution = ChannelExecution.FromChannel(channel.SourceAdapter, channel.DetailAdapter,
            channel.WriteMode, channel.ExtraJson);
        var detail = new TaskDetail(
            channel.Id,
            RoundTypes.List,
            execution.Crawl?.BatchLimit ?? _options.DefaultBatchLimit, Execution: execution,
            MaxRuntimeSeconds: _options.MaxRuntimeSeconds);

        return new TaskPlan(channel.Id, TaskTypes.ChannelRound, detail, channel.UpdateTime);
    }
}
