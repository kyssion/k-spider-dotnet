using System.Runtime.ExceptionServices;

namespace KSpider.Process;

/// <summary>周期只决定批次顺序和故障汇报，两个批次各自负责事务、退避与提交确认。</summary>
internal static class ArticleCycle
{
    /// <summary>重放先释放作业锁，再执行一次增量。已知存储故障留到轮末，取消和其他异常立即向上传递。</summary>
    internal static async Task RunAsync(Func<CancellationToken, Task> replay, Func<CancellationToken, Task> incremental,
        CancellationToken ct)
    {
        var replayFailure = await AttemptAsync(replay, ct);
        var incrementalFailure = await AttemptAsync(incremental, ct);

        if (replayFailure is not null && incrementalFailure is not null)
        {
            throw new KDbException(replayFailure, incrementalFailure);
        }
        if ((replayFailure ?? incrementalFailure) is { } failure)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
    }

    /// <summary>检查批次之间到达的停机请求，避免重放结束后再开启新的增量事务。</summary>
    private static async Task<KDbException?> AttemptAsync(Func<CancellationToken, Task> batch, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            await batch(ct);
            return null;
        }
        catch (KDbException error)
        {
            return error;
        }
    }

    /// <summary>数据库错误可能包含连接参数和原文。只报告阶段、底层类型与已确认提交的隔离数量。</summary>
    internal static string Describe(KDbException error)
    {
        var cause = error.GetBaseException().GetType().Name;
        if (error.IncrementalFailure is { } incremental)
        {
            var result = incremental.IsolatedCount > 0
                ? DescribeIsolation(incremental.IsolatedCount)
                : $"本轮增量存储失败（{incremental.GetBaseException().GetType().Name}）";
            return $"本轮重放存储失败（{cause}）。{result}";
        }
        return error.IsolatedCount > 0
            ? DescribeIsolation(error.IsolatedCount)
            : $"周期加工存储失败，请检查作业状态和数据库（{cause}）";
    }

    private static string DescribeIsolation(int count) => $"本轮增量已提交，隔离 {count} 条拒写，请在运行保障核对";
}
