namespace KSpider.Admin.Repository.Exceptions;

/// <summary>
///     数据访问异常边界。
/// </summary>
/// <remarks>
///     调用方应把 <see cref="KDbException" /> 与“数据本身失败”分开：前者表示数据库不可达、
///     SQL 失败或映射异常，不应消耗业务重试计数；后者由任务状态机按 run_failed 处理。
/// </remarks>
public sealed class KDbException : Exception
{
    /// <summary>
    ///     包装底层数据库异常。
    /// </summary>
    /// <param name="message">面向日志的错误描述。</param>
    /// <param name="innerException">原始异常。</param>
    public KDbException(string message, Exception innerException) : base(message, innerException)
    {
    }

    /// <summary>连接、授权、系统资源或基线缺失会影响全库。行级约束、触发器和锁冲突由单项隔离。</summary>
    internal bool IsUnavailable => InnerException switch
    {
        Npgsql.PostgresException error => error.SqlState[..2] is "08" or "28" or "53" or "58"
            || error.SqlState is "57P01" or "57P02" or "57P03" or "42P01" or "42703" or "42501",
        // 回滚无法确认时，驱动可能只给出事务已释放，不能按首个约束错误继续逐行调度。
        RollbackFailureException or Npgsql.NpgsqlException or TimeoutException or IOException => true,
        _ => false,
    };

    /// <summary>服务端明确拒写时无需额外扫描历史。其余故障不能排除语句已经提交。</summary>
    internal bool MayHaveCommitted => InnerException is not Npgsql.PostgresException || IsUnavailable;
}
