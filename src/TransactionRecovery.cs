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

/// <summary>保存点已恢复，但登记隔离或退避再次失败。由外层决定整笔回滚是否成功。</summary>
internal sealed class FailureRecordingException(Exception original, Exception recording)
    : Exception("故障登记失败", original)
{
    internal Exception RecordingError { get; } = recording;

    /// <summary>两次拒写都可能夹带原文或连接参数，普通日志只保留异常类型。</summary>
    public override string ToString() =>
        $"{Message}（原始异常 {GetBaseException().GetType().Name}，登记异常 {RecordingError.GetType().Name}）";
}

/// <summary>三个服务共用回滚的失败边界。提交异常不进入这里，回滚成功后的业务分类仍由各仓储决定。</summary>
internal static class TransactionRecovery
{
    /// <summary>请求被取消时也必须尝试整笔回滚。仅在驱动确认后才允许调用方继续处理原异常。</summary>
    internal static Task RollbackAfterFailureAsync(this DataConnectionTransaction transaction, Exception original) =>
        AttemptAsync(original, () => transaction.RollbackAsync(CancellationToken.None));

    /// <summary>保存点恢复确认后才能登记退避或隔离。两步失败的含义不同，均交给仓储回滚整笔事务。</summary>
    internal static async Task RestoreAndRecordAsync(this DataConnection db, string rollbackSql, Exception original,
        Func<Task> record, CancellationToken ct)
    {
        await AttemptAsync(original, () => db.ExecuteAsync(rollbackSql, ct));
        try
        {
            await record();
        }
        // 资源未命中时原样重抛的首因、取消和程序错误都不属于第二次存储失败。
        catch (Exception error) when (!ReferenceEquals(original, error) &&
            error is Npgsql.NpgsqlException or LinqToDB.LinqToDBException or TimeoutException)
        {
            throw new FailureRecordingException(original, error);
        }
    }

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
