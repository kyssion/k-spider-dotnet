using LinqToDB.Data;

namespace KSpider.Process;

/// <summary>当前事务锁定的一条排队重放作业。只写本批的进度或退避信息，提交与回滚由仓储统一决定。</summary>
internal sealed record ArticleReplay(long Id, long StartId, long EndId, long LastId)
{
    /// <summary>作业行锁先于保存点取得，文章回滚后仍独占作业，防止其他进程抢先推进游标。</summary>
    internal static async Task<ArticleReplay?> LockAsync(DataConnection db, CancellationToken ct)
    {
        return (await db.QueryToListAsync(r => new ArticleReplay(r.GetInt64(0), r.GetInt64(1),
            r.GetInt64(2), r.GetInt64(3)), """
            SELECT id,from_id,to_id,last_id FROM sys_article_job
            WHERE kind='replay' AND status='queued' AND (next_attempt_at IS NULL OR next_attempt_at<=now())
            ORDER BY update_time,id LIMIT 1 FOR UPDATE SKIP LOCKED
            """, ct)).SingleOrDefault();
    }

    /// <summary>保存点留在作业锁之后。失败时撤销本批文章和局部超时设置，仍持锁登记本次退避。</summary>
    internal async Task<BatchOptions> BeginBatchAsync(DataConnection db, BatchOptions batch, int commandTimeout, CancellationToken ct)
    {
        await db.ExecuteAsync("SAVEPOINT replay_batch", ct);
        await LimitWaitAsync(db, commandTimeout, ct);
        return batch with { From = Math.Max(StartId, LastId + 1), To = EndId };
    }

    /// <summary>让数据库先报告等锁失败，客户端仍有机会回滚保存点。多行依次等锁时还有语句总上限。</summary>
    private static async Task LimitWaitAsync(DataConnection db, int commandTimeout, CancellationToken ct)
    {
        var seconds = Math.Min(commandTimeout, int.MaxValue / 800);
        // pg_settings 的两个参数均以毫秒计。零代表无限制，已有更严格的会话设置必须保留。
        var wait = seconds == 0 ? 2000 : Math.Min(2000, seconds * 500);
        await db.ExecuteAsync("""
            SELECT set_config(name,least(nullif(setting::int,0),
                CASE name WHEN 'lock_timeout' THEN @wait ELSE @statement END)::text,true)
            FROM pg_settings
            WHERE name='lock_timeout' OR (name='statement_timeout' AND @statement>0)
            """, ct, new DataParameter("wait", wait), new DataParameter("statement", seconds * 800));
    }

    /// <summary>未读满或到达闭区间末端表示扫描完成，内容失败仍随本批累计。</summary>
    internal async Task AdvanceAsync(DataConnection db, int limit, ArticleBatchProgress progress, CancellationToken ct)
    {
        await db.ExecuteAsync("""
            UPDATE sys_article_job SET last_id=greatest(last_id,@last), update_time=clock_timestamp(),
                last_progress_at=CASE WHEN @last>last_id THEN clock_timestamp() ELSE last_progress_at END,
                succeeded=succeeded+@ok, failed=failed+@failed, skipped=coalesce(skipped,0)+@skipped,
                storage_failures=0, storage_detail_id=NULL, storage_input_time=NULL, last_error=NULL, next_attempt_at=NULL,
                status=CASE WHEN @done THEN 'completed' ELSE 'queued' END
            WHERE id=@id
            """, ct, new DataParameter("last", progress.LastId), new DataParameter("ok", progress.Succeeded),
            new DataParameter("skipped", progress.Skipped), new DataParameter("failed", progress.Failed),
            new DataParameter("done", progress.Scanned < limit || progress.LastId >= EndId),
            new DataParameter("id", Id));
    }

    /// <summary>仅撤销本批文章写入，保留作业锁，在同一事务登记故障与退避位置。</summary>
    internal async Task RecordFailureAsync(DataConnection db, ArticleQueue.Input? writing, Exception error, CancellationToken ct)
    {
        await db.RestoreAndRecordAsync("ROLLBACK TO SAVEPOINT replay_batch", error, () =>
            db.ExecuteAsync("""
                UPDATE sys_article_job SET storage_failures=storage_failures+1, update_time=clock_timestamp(),
                    storage_detail_id=@detail::bigint,storage_input_time=@input::timestamptz,
                    last_error=@error, status=CASE WHEN storage_failures>=4 THEN 'paused' ELSE 'queued' END,
                    next_attempt_at=CASE WHEN storage_failures<4
                        THEN clock_timestamp()+interval '5 seconds'*power(2,storage_failures) END
                WHERE id=@id
                """, ct, new DataParameter("id", Id),
                new DataParameter("detail", writing?.Id),
                new DataParameter("input", writing?.UpdatedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
                new DataParameter("error", error is Npgsql.PostgresException pg
                    ? $"重放存储失败（{pg.SqlState}）" : "重放存储失败")), ct);
    }
}
