using System.Collections.Frozen;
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

/// <summary>只在单次事务内使用。扫描数包含跳过和隔离的行，重放游标不能只按成功数推进。</summary>
internal sealed class ArticleBatchProgress
{
    internal int Scanned { get; set; }
    internal long LastId { get; set; }
    internal int Skipped { get; set; }
    internal int Failed { get; set; }
    internal int Rejected { get; set; }
    internal int Succeeded => Scanned - Skipped - Failed - Rejected;

    // 只在写入期间保留当前输入，重放失败时凭编号和版本阻止增量误接手。
    internal ArticleQueue.Input? Writing { get; set; }
    // 增量隔离后仍要提交健康结果。第一次拒写的原因留到提交成功后报告。
    internal Npgsql.PostgresException? FirstRejection { get; set; }
}

/// <summary>逐条记录输入版本代替单一高水位。晚提交、锁冲突或取消均可在下一批重新发现。</summary>
internal sealed class ArticleRepository(string connection)
{
    // 独立命令不访问作业队列。周期重放推进区间游标，周期增量更新心跳，三者互斥。
    private enum BatchKind { Standalone, QueuedReplay, Incremental }

    // 同花顺文章和快讯共用主机，必须按 SQL 匹配的解析器编码取用，不能按主机建索引。
    private static readonly FrozenDictionary<string, ArticleParser> Parsers =
        ArticleParser.All.ToFrozenDictionary(parser => parser.Code, StringComparer.Ordinal);

    private readonly DataOptions _options = new DataOptions().UsePostgreSQL(connection);

    // 等锁时间不应抵扣退避时长，用同一写入语句的时间作为结果时间和重试基准。
    private const string Save = """
        INSERT INTO processed_article
            (detail_id,input_update_time,parser_code,parser_version,source_url,title,body,published_at,status,fail_count,next_retry_at,last_error,update_time)
        SELECT id,update_time,@code,@version,fetch_url,@title::text,@body::text,@published::timestamptz,
            CASE WHEN @count=0 THEN 'success' ELSE 'failed' END,@count,
            CASE WHEN @count>0 THEN statement_timestamp()+interval '1 minute'*least(60,power(2,least(6,@count-1))) END,
            CASE WHEN @count>0 THEN '标题或正文无效' END,statement_timestamp()
        FROM data_detail WHERE id=@id
        ON CONFLICT (detail_id) DO UPDATE SET
            input_update_time=excluded.input_update_time, parser_code=excluded.parser_code,
            parser_version=excluded.parser_version, source_url=excluded.source_url,
            title=excluded.title,body=excluded.body,published_at=excluded.published_at,status=excluded.status,fail_count=excluded.fail_count,
            next_retry_at=excluded.next_retry_at,last_error=excluded.last_error,update_time=excluded.update_time
        """;

    // 每条增量仍有独立保存点。将相邻语句同送，成功路径减少两次往返。
    // 清理和释放必须在文章拒写的捕获范围之外，任一失败仍回滚整批。
    private const string SaveIncremental = "SAVEPOINT article_write;\n" + Save;
    private const string ClearFault = "DELETE FROM sys_article_fault WHERE detail_id=@id";
    private const string FinishIncremental = ClearFault + "; RELEASE SAVEPOINT article_write";

    // 详情行已经 FOR UPDATE。新版本先移除旧记录，保证旧的人工恢复请求不能作用于新故障。
    private const string Isolate = """
        DELETE FROM sys_article_fault f USING data_detail d
        WHERE f.detail_id=@id AND d.id=f.detail_id
          AND (f.input_time<>d.update_time OR f.parser_code<>@code OR f.parser_version<>@version);
        INSERT INTO sys_article_fault AS f(detail_id,input_time,parser_code,parser_version,attempts,last_error,next_attempt_at)
        SELECT id,update_time,@code,@version,1,@error,clock_timestamp()+interval '5 seconds' FROM data_detail WHERE id=@id
        ON CONFLICT(detail_id) DO UPDATE SET
          attempts=f.attempts+1,last_error=@error,update_time=clock_timestamp(),
          next_attempt_at=CASE WHEN f.attempts<4 THEN clock_timestamp()+interval '5 seconds'*power(2,f.attempts) END
        """;

    /// <summary>独立命令仅按已扫描的详情推进区间，未匹配解析器的记录也占用扫描名额。</summary>
    internal async Task<(int Succeeded, int Failed, long LastId)> RunAsync(BatchOptions batch, CancellationToken ct)
    {
        // 增量命令只处理一批。显式重放按主键翻页，避免较大区间被批量上限截断。
        var succeeded = 0;
        var failed = 0;
        var lastId = 0L;
        do
        {
            var result = await RunBatchAsync(batch, BatchKind.Standalone, ct);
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
            token => RunBatchAsync(batch, BatchKind.QueuedReplay, token),
            token => RunBatchAsync(batch, BatchKind.Incremental, token), ct);
    }

    /// <summary>作业游标与文章在同一事务提交。增量只隔离明确拒写的单行，重放失败则回退整批。</summary>
    private async Task<(int Succeeded, int Failed, long LastId, int Scanned)> RunBatchAsync(
        BatchOptions batch, BatchKind kind, CancellationToken ct)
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
    private async Task<KDbException?> ProcessBatchAsync(DataConnection db, BatchOptions batch, BatchKind kind,
        ArticleBatchProgress progress, CancellationToken ct)
    {
        ArticleReplay? job = null;
        if (kind == BatchKind.QueuedReplay)
        {
            job = await ArticleReplay.LockAsync(db, ct);
            if (job is null)
            {
                return null;
            }
        }

        try
        {
            if (job is not null)
            {
                var timeout = new Npgsql.NpgsqlConnectionStringBuilder(connection).CommandTimeout;
                batch = await job.BeginBatchAsync(db, batch, timeout, ct);
            }
            var selection = await ArticleQueue.TakeAsync(db, batch, kind == BatchKind.Incremental, ct);
            await WriteRowsAsync(db, selection.Rows, kind, progress, ct);
            if (job is not null)
            {
                await job.AdvanceAsync(db, batch.Limit, progress, ct);
            }
            else if (kind == BatchKind.Incremental)
            {
                await ArticleQueue.SaveHeartbeatAsync(db, batch, selection,
                    progress.LastId, progress.Succeeded, progress.Failed, ct);
            }
            return progress.FirstRejection is null ? null : new KDbException(progress.FirstRejection, progress.Rejected);
        }
        catch (Exception error) when (job is not null && !ct.IsCancellationRequested &&
            error is Npgsql.PostgresException or LinqToDBException or TimeoutException)
        {
            // 保留作业锁，退回本批保存点。只有退避写入成功才允许提交。
            await job.RecordFailureAsync(db, progress.Writing, error, ct);
            return new KDbException(error);
        }
    }

    /// <summary>逐篇读取原文。解析失败计入内容退避，存储拒写走独立保存点，二者不能重复计数。</summary>
    private static async Task WriteRowsAsync(DataConnection db, List<ArticleQueue.Input> rows, BatchKind kind,
        ArticleBatchProgress progress, CancellationToken ct)
    {
        var incremental = kind == BatchKind.Incremental;
        progress.Scanned = rows.Count;
        progress.LastId = rows.LastOrDefault()?.Id ?? 0;
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            if (row.Code is null)
            {
                progress.Skipped++;
                continue;
            }
            var parser = Parsers[row.Code];
            var id = new DataParameter("id", row.Id);
            var raw = await db.ExecuteAsync<byte[]>("SELECT raw FROM data_detail WHERE id=@id", ct, id);
            var article = parser.Parse(raw, row.Address);
            progress.Writing = row;
            try
            {
                await db.ExecuteAsync(incremental ? SaveIncremental : Save, ct, id, new DataParameter("code", parser.Code),
                    new DataParameter("version", parser.Version), new DataParameter("title", article?.Title),
                    new DataParameter("published", article?.PublishedAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
                    new DataParameter("body", article?.Body), new DataParameter("count", article is null ? row.Failures + 1 : 0));
                if (article is null)
                {
                    progress.Failed++;
                }
            }
            catch (Npgsql.PostgresException ex) when (incremental && !ct.IsCancellationRequested &&
                (ex.SqlState[..2] is "22" or "23" || ex.SqlState == "P0001"))
            {
                // 只识别结果写入明确返回的数据与约束拒绝。连接、超时、隔离表异常仍回滚整批。
                await db.RestoreAndRecordAsync("ROLLBACK TO SAVEPOINT article_write", ex, async () =>
                {
                    await db.ExecuteAsync(Isolate, ct, id, new DataParameter("code", parser.Code),
                        new DataParameter("version", parser.Version), new DataParameter("error", $"增量存储失败（{ex.SqlState}）"));
                    await db.ExecuteAsync("RELEASE SAVEPOINT article_write", ct);
                }, ct);
                progress.FirstRejection ??= ex;
                progress.Rejected++;
                progress.Writing = null;
                continue;
            }
            if (kind != BatchKind.Standalone)
            {
                await db.ExecuteAsync(incremental ? FinishIncremental : ClearFault, ct, id);
            }
            progress.Writing = null;
        }
    }
}
