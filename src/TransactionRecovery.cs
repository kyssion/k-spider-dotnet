using LinqToDB.Data;

namespace KSpider;

/// <summary>只有事务体已失败且回滚也未确认时才创建。主异常链保留首因，回滚错误单独供仓储诊断。</summary>
internal sealed class RollbackFailureException(Exception original, Exception rollback)
    : Exception("回滚未确认", original)
{
    internal Exception RollbackError { get; } = rollback;

    /// <summary>宿主可能直接格式化整个异常链。两侧的消息都可能带有连接参数或拒写行，只输出类型。</summary>
    public override string ToString() =>
        $"{Message}（原始异常 {GetBaseException().GetType().Name}，回滚异常 {RollbackError.GetType().Name}）";
}

/// <summary>三个服务共用回滚的失败边界。提交异常不进入这里，回滚成功后的业务分类仍由各仓储决定。</summary>
internal static class TransactionRecovery
{
    /// <summary>请求被取消时也必须尝试整笔回滚。仅在驱动确认后才允许调用方继续处理原异常。</summary>
    internal static Task RollbackAfterFailureAsync(this DataConnectionTransaction transaction, Exception original) =>
        AttemptAsync(original, () => transaction.RollbackAsync(CancellationToken.None));

    /// <summary>保存点回滚后还要在事务内写退避或隔离记录，沿用调用方取消令牌。</summary>
    internal static Task RestoreSavepointAsync(this DataConnection db, string sql, Exception original, CancellationToken ct) =>
        AttemptAsync(original, () => db.ExecuteAsync(sql, ct));

    private static async Task AttemptAsync(Exception original, Func<Task> rollback)
    {
        try
        {
            await rollback();
        }
        catch (Exception failure)
        {
            throw new RollbackFailureException(original, failure);
        }
    }
}
