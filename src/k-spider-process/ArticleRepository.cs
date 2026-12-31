using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Process;

/// <summary>存储故障不计入正文错误，只有确认提交后才能报告成功隔离的行数。</summary>
internal sealed class KDbException(Exception inner, int isolatedCount = 0) : Exception("文章加工存储失败", inner)
{
    /// <summary>双失败时主异常链仍指向最先失败的重放，增量保留独立的异常链和已提交隔离数。</summary>
    internal KDbException(KDbException replay, KDbException incremental) : this(replay, incremental.IsolatedCount)
    {
        IncrementalFailure = incremental;
    }

    /// <summary>仅在同轮两批均发生存储故障时存在。单批异常保留原有类型、堆栈和内部异常。</summary>
    internal KDbException? IncrementalFailure { get; }

    internal int IsolatedCount { get; } = isolatedCount;
}

/// <summary>独立命令不访问作业队列。周期重放推进区间游标，周期增量更新心跳。</summary>
internal enum ArticleBatchKind { Standalone, QueuedReplay, Incremental }

/// <summary>逐条记录输入版本代替单一高水位。晚提交、锁冲突或取消均可在下一批重新发现。</summary>
internal sealed class ArticleRepository(string connection)
{
    private readonly DataOptions _options = new DataOptions().UsePostgreSQL(connection);

    /// <summary>独立命令仅按已扫描的详情推进区间，未匹配解析器的记录也占用扫描名额。</summary>
    internal async Task<(int Succeeded, int Failed, long LastId)> RunAsync(BatchOptions batch, CancellationToken ct)
    {
        // 增量命令只处理一批。显式重放按主键翻页，避免较大区间被批量上限截断。
        var succeeded = 0;
        var failed = 0;
        var lastId = 0L;
        do
        {
            var result = await RunBatchAsync(batch, ArticleBatchKind.Standalone, ct);
            succeeded += result.Succeeded;
            failed += result.Failed;
            if (result.LastId == 0)
            {
                break;
            }
            lastId = result.LastId;
            if (!batch.From.HasValue || lastId >= batch.To || result.Scanned < batch.Limit)
            {
                break;
            }
            batch = batch with { From = lastId + 1 };
        } while (true);
        return (succeeded, failed, lastId);
    }

    /// <summary>周期内两种工作独立提交。没有重放也必须留下增量巡检记录。</summary>
    internal Task RunCycleAsync(int limit, CancellationToken ct)
    {
        var batch = new BatchOptions(limit, null, null);
        return ArticleCycle.RunAsync(
            token => RunBatchAsync(batch, ArticleBatchKind.QueuedReplay, token),
            token => RunBatchAsync(batch, ArticleBatchKind.Incremental, token), ct);
    }

    /// <summary>作业游标与文章在同一事务提交。增量只隔离明确拒写的单行，重放失败则回退整批。</summary>
    private async Task<(int Succeeded, int Failed, long LastId, int Scanned)> RunBatchAsync(
        BatchOptions batch, ArticleBatchKind kind, CancellationToken ct)
    {
        try
        {
            await using var db = new DataConnection(_options);
            await using var transaction = await db.BeginTransactionAsync(ct);
            var progress = new ArticleBatchProgress();
            KDbException? reportAfterCommit;
            try
            {
                reportAfterCommit = await ProcessBatchAsync(db, batch, kind, progress, ct);
            }
            catch (Exception error)
            {
                await transaction.RollbackAfterFailureAsync(error);
                throw;
            }

            // 提交时数据库可能已经终止事务。此处只由 await using 释放事务，避免再次回滚掩盖原始错误。
            // 提交未确认时不报告已隔离数，也不补写退避，下一轮按库内游标恢复。
            await transaction.CommitAsync(ct);
            reportAfterCommit ??= progress.CommittedFailure();
            if (reportAfterCommit is not null)
            {
                throw reportAfterCommit;
            }
            return (progress.Succeeded, progress.Failed, progress.LastId, progress.Scanned);
        }
        catch (Exception ex) when (ex is RollbackFailureException or FailureRecordingException
            or Npgsql.NpgsqlException or LinqToDBException or TimeoutException)
        {
            throw new KDbException(ex);
        }
    }

    /// <summary>返回需要在提交后报告的存储故障。未能完成隔离、退避或心跳写入时直接抛出，交由外层回滚。</summary>
    private async Task<KDbException?> ProcessBatchAsync(DataConnection db, BatchOptions batch, ArticleBatchKind kind,
        ArticleBatchProgress progress, CancellationToken ct)
    {
        ArticleReplay? job = null;
        if (kind == ArticleBatchKind.QueuedReplay)
        {
            job = await ArticleReplay.LockAsync(db, ct);
            if (job is null)
            {
                return null;
            }
        }

        var writer = new ArticleRowWriter(db, kind);
        try
        {
            if (job is not null)
            {
                var timeout = new Npgsql.NpgsqlConnectionStringBuilder(connection).CommandTimeout;
                batch = await job.BeginBatchAsync(db, batch, timeout, ct);
            }
            var selection = await ArticleQueue.TakeAsync(db, batch, kind == ArticleBatchKind.Incremental, ct);
            foreach (var row in selection.Rows)
            {
                var result = await writer.WriteAsync(row, ct);
                progress.Record(row.Id, result);
            }
            if (job is not null)
            {
                await job.AdvanceAsync(db, batch.Limit, progress, ct);
            }
            else if (kind == ArticleBatchKind.Incremental)
            {
                await ArticleQueue.SaveHeartbeatAsync(db, batch, selection,
                    progress.LastId, progress.Succeeded, progress.Failed, ct);
            }
            return null;
        }
        catch (Exception error) when (job is not null && !ct.IsCancellationRequested &&
            error is Npgsql.PostgresException or LinqToDBException or TimeoutException)
        {
            // 保留作业锁，退回本批保存点。只有退避写入成功才允许提交。
            await job.RecordFailureAsync(db, writer.Writing, error, ct);
            return new KDbException(error);
        }
    }
}
