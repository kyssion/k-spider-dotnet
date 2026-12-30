using KSpider.Admin.Tasks;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>只将状态机的封闭枚举映射成 SQL 常量。外部输入仍走参数，不能拼入状态列表。</summary>
internal static class TaskStatusSql
{
    // 非终态任务占用渠道互斥。节点只为可能仍在执行的代次保留槽位。
    internal static readonly string NonTerminal = Values(status => !status.IsTerminal());
    internal static readonly string Terminal = Values(status => status.IsTerminal());
    internal static readonly string NodeSlots = Values(status => status.MayBeHeldByNode());

    // 总览与巡检包含已放弃的轮次，人工重试资格则由状态机单独决定。
    internal static readonly string ReportedFailures = Values(status =>
        status.IsFailedAttempt() || status == AdminTaskStatus.Abandoned);
    internal static readonly string ManualRetry = Values(status => TaskStateMachine.CanRetryManually(status.ToDbValue()));

    private static string Values(Func<AdminTaskStatus, bool> include) =>
        string.Join(",", Enum.GetValues<AdminTaskStatus>().Where(include).Select(status => $"'{status.ToDbValue()}'"));
}
