using System.Text.Json;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;

namespace KSpider.Admin.Scheduler;

/// <summary>
///     在确认到期且没有在途任务后，只用渠道和节点快照判定能否建单。
///     不写等待缓存或占用名额，数据库仍在建单事务中复核。
/// </summary>
internal sealed class RoundAdmission(TaskPlanner planner, NodeSelector selector)
{
    /// <summary>调用方只对可执行的计划发起建单，其余结果用于更新诊断。</summary>
    internal abstract record Decision;
    internal sealed record Ready(TaskPlan Plan, NodeSnapshot Node) : Decision;
    internal sealed record InvalidRule : Decision;

    /// <summary>定时等待原因供值守排查，手动提交返回本次操作的错误提示。</summary>
    internal sealed record Waiting(string Reason, string Error) : Decision;

    // 心跳预筛和数据库锁内复核都可能发现满载，二者必须给出相同的处置提示。
    internal static readonly Waiting AtCapacity = new("匹配节点已满载", "匹配节点已满，请稍后重试");

    /// <summary>冻结本轮执行参数。手动入口保留同样的能力门槛，只关闭建单时的周期复核。</summary>
    internal Decision Evaluate(ChannelRecord channel, IReadOnlyList<NodeSnapshot> nodes, bool scheduled)
    {
        TaskPlan plan;
        try
        {
            plan = planner.CreateListRound(channel) with { Scheduled = scheduled };
        }
        catch (Exception error) when (error is JsonException or FormatException)
        {
            return new InvalidRule();
        }

        if (Select(nodes, plan, channel.Waiting) is { } node)
        {
            return new Ready(plan, node);
        }

        // 兼容节点即使满载仍具备执行能力，不能误报适配器或域名缺失。
        if (nodes.Any(candidate => candidate.CanExecute(plan.Detail.Execution)))
        {
            return AtCapacity;
        }
        var reason = nodes.Count == 0 ? "无在线采集节点" : "在线节点能力不符，请核对适配器、执行版本和允许域名";
        return new Waiting(reason, "没有匹配的在线节点，请检查适配器和允许域名");
    }

    /// <summary>首次选点与明确拒写后的换点共用冻结计划、历史回填偏好和节点容量配置。</summary>
    internal NodeSnapshot? Select(IReadOnlyList<NodeSnapshot> nodes, TaskPlan plan, string[][] waiting) =>
        NodeSelector.Select(nodes, plan.Detail.Execution, waiting, selector.Capacity);
}
