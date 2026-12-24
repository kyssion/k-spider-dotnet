using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Process;

/// <summary>存储故障不计入正文错误，只有确认提交后才能报告成功隔离的行数。</summary>
internal sealed class KDbException(Exception inner, int isolatedCount = 0) : Exception("文章加工存储失败", inner)
{
    internal int IsolatedCount { get; } = isolatedCount;
}

/// <summary>逐条记录输入版本代替单一高水位。晚提交、锁冲突或取消均可在下一批重新发现。</summary>
internal sealed class ArticleRepository(string connection)
{
    private sealed record Input(long Id, string? Code, int Failures, DateTime UpdatedAt);
    private readonly DataOptions _options = new DataOptions().UsePostgreSQL(connection);

    // 只锁定主键，逐条加载大字段，避免把整批原始载荷同时放进内存。
    private static readonly string Candidates = $"""
        SELECT d.id,p.code,CASE WHEN {ArticleInputs.Current} THEN a.fail_count ELSE 0 END,d.update_time,a.id AS article_id
        FROM data_detail d
        LEFT JOIN processed_article a ON a.detail_id=d.id
        {ArticleInputs.Join}
        WHERE CASE WHEN @start::bigint IS NOT NULL THEN d.id BETWEEN @start AND @finish::bigint
            ELSE p.code IS NOT NULL AND (a.id IS NULL OR NOT {ArticleInputs.Current} OR a.next_retry_at<=now()) END
        """;
    // 只隔离同一条已确认拒写的输入版本。独立命令不依赖作业表，其他重放仍按显式闭区间扫描。
    private static readonly string Incremental = Candidates + $"""

        AND NOT EXISTS (SELECT 1 FROM sys_article_fault f WHERE {ArticleInputs.ActiveFault}
            AND (f.next_attempt_at IS NULL OR f.next_attempt_at>now()))
        AND NOT EXISTS (SELECT 1 FROM sys_article_job blocked
            WHERE blocked.storage_failures>0 AND blocked.status IN ('queued','paused')
              AND blocked.storage_detail_id=d.id AND blocked.storage_input_time=d.update_time)
        """;
    private const string OrderAndLock = """

        ORDER BY CASE WHEN @start::bigint IS NULL THEN d.update_time END,d.id
        LIMIT @limit FOR UPDATE OF d
        """;

    /// <summary>同一事务先各取份额，再把未用名额给另一类。跳过外部锁，补取时显式排除自己已经锁住的详情。</summary>
    private static async Task<List<long>> TakeFairAsync(DataConnection db, int limit, bool retryFirst, CancellationToken ct)
    {
        var selected = new List<long>(limit);
        async Task TakeAsync(bool retry, int count)
        {
            if (count <= 0)
            {
                return;
            }
            // 候选条件与巡检计数共享。版本不再匹配的旧失败必须作为新输入处理。
            var lane = retry
                ? $" AND {ArticleInputs.Current} IS TRUE ORDER BY a.next_retry_at,d.id"
                : $" AND {ArticleInputs.Current} IS NOT TRUE ORDER BY d.update_time,d.id";
            // 先按既有次序锁详情，再检查已有结果。外层按需读取，受锁结果不占名额。
            // 不能在 LEFT JOIN 可空侧直接加行锁，也不能在排序前锁住全部候选文章。
            var sql = $"""
                WITH picked AS MATERIALIZED (
                    {Incremental} AND d.id<>ALL(@taken::bigint[]) {lane} FOR UPDATE OF d SKIP LOCKED
                )
                SELECT picked.id FROM picked WHERE picked.article_id IS NULL OR EXISTS (
                    SELECT FROM processed_article target WHERE target.id=picked.article_id
                    FOR NO KEY UPDATE SKIP LOCKED
                ) LIMIT @limit
                """;
            var rows = await db.QueryToListAsync(r => r.GetInt64(0), sql, ct,
                [.. ArticleInputs.Parameters(), new DataParameter("start", (long?)null), new DataParameter("finish", (long?)null),
                    new DataParameter("taken", selected.ToArray()), new DataParameter("limit", count)]);
            selected.AddRange(rows);
        }

        var share = (limit + 1) / 2;
        await TakeAsync(retryFirst, share);
        var full = selected.Count == share;
        await TakeAsync(!retryFirst, limit - selected.Count);
        if (full)
        {
            await TakeAsync(retryFirst, limit - selected.Count);
        }
        return selected;
    }

    // 等锁时间不应抵扣退避时长，用同一写入语句的时间作为结果时间和重试基准。
    private const string Save = """
        INSERT INTO processed_article
            (detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,fail_count,next_retry_at,last_error,update_time)
        SELECT id,update_time,@code,@version,fetch_url,@title::text,@body::text,
            CASE WHEN @count=0 THEN 'success' ELSE 'failed' END,@count,
            CASE WHEN @count>0 THEN statement_timestamp()+interval '1 minute'*least(60,power(2,least(6,@count-1))) END,
            CASE WHEN @count>0 THEN '标题或正文无效' END,statement_timestamp()
        FROM data_detail WHERE id=@id
        ON CONFLICT (detail_id) DO UPDATE SET
            input_update_time=excluded.input_update_time, parser_code=excluded.parser_code,
            parser_version=excluded.parser_version, source_url=excluded.source_url,
            title=excluded.title,body=excluded.body,status=excluded.status,fail_count=excluded.fail_count,
            next_retry_at=excluded.next_retry_at,last_error=excluded.last_error,update_time=excluded.update_time
        """;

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

    internal async Task<(int Succeeded, int Failed, long LastId)> RunAsync(BatchOptions batch, CancellationToken ct)
    {
        // 增量命令只处理一批。显式重放按主键翻页，避免较大区间被批量上限截断。
        var succeeded = 0;
        var failed = 0;
        var lastId = 0L;
        do
        {
            var result = await RunBatchAsync(batch, ct);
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

    // 周期内两种工作独立提交。没有重放也必须留下增量巡检记录。
    internal async Task RunCycleAsync(int limit, CancellationToken ct)
    {
        var batch = new BatchOptions(limit, null, null);
        try
        {
            await RunBatchAsync(batch, ct, queued: true);
        }
        catch (KDbException)
        {
            // 旧区间的约束冲突不能阻塞新文章。保留原异常让宿主记录重放失败。
            await RunBatchAsync(batch, ct, incremental: true);
            throw;
        }
        await RunBatchAsync(batch, ct, incremental: true);
    }

    /// <summary>让数据库先报告等锁失败，客户端仍有机会回滚保存点。多行依次等锁时还有语句总上限。</summary>
    private async Task LimitReplayWaitAsync(DataConnection db, CancellationToken ct)
    {
        var seconds = Math.Min(new Npgsql.NpgsqlConnectionStringBuilder(connection).CommandTimeout, int.MaxValue / 800);
        // pg_settings 的两个参数均以毫秒计。零代表无限制，已有更严格的会话设置必须保留。
        var wait = seconds == 0 ? 2000 : Math.Min(2000, seconds * 500);
        await db.ExecuteAsync("""
            SELECT set_config(name,least(nullif(setting::int,0),
                CASE name WHEN 'lock_timeout' THEN @wait ELSE @statement END)::text,true)
            FROM pg_settings
            WHERE name='lock_timeout' OR (name='statement_timeout' AND @statement>0)
            """, ct, new DataParameter("wait", wait), new DataParameter("statement", seconds * 800));
    }

    private sealed record Replay(long Id, long From, long To, long Last);

    private async Task<(int Succeeded, int Failed, long LastId, int Scanned)> RunBatchAsync(BatchOptions batch,
        CancellationToken ct, bool queued = false, bool incremental = false)
    {
        try
        {
            await using var db = new DataConnection(_options);
            await using var transaction = await db.BeginTransactionAsync(ct);
            Replay? job = null;
            Input? writing = null;
            Npgsql.PostgresException? isolated = null;
            var rejected = 0;
            try
            {
                if (queued)
                {
                    // 队列行锁与详情写入共享事务，进程中断时无需回收租约。
                    job = (await db.QueryToListAsync(r => new Replay(r.GetInt64(0), r.GetInt64(1),
                        r.GetInt64(2), r.GetInt64(3)), """
                        SELECT id,from_id,to_id,last_id FROM sys_article_job
                        WHERE kind='replay' AND status='queued' AND (next_attempt_at IS NULL OR next_attempt_at<=now())
                        ORDER BY update_time,id LIMIT 1 FOR UPDATE SKIP LOCKED
                        """, ct)).SingleOrDefault();
                    if (job is null)
                    {
                        await transaction.CommitAsync(ct);
                        return default;
                    }
                    batch = batch with { From = Math.Max(job.From, job.Last + 1), To = job.To };
                    // 作业锁在保存点之前获取，回滚文章后仍排他持有，避免另一进程先推进游标。
                    await db.ExecuteAsync("SAVEPOINT replay_batch", ct);
                    await LimitReplayWaitAsync(db, ct);
                }
                var parsers = ArticleParser.All;
                DataParameter[] Parameters() =>
                [
                    .. ArticleInputs.Parameters(),
                    new DataParameter("limit", batch.Limit), new DataParameter("start", batch.From),
                    new DataParameter("finish", batch.To),
                ];
                // 与批次心跳一起持久化轮转，重启不会反复让同一类获得唯一名额。
                var retryFirst = incremental && batch.Limit % 2 == 1 && await db.ExecuteAsync<bool>("""
                    SELECT NOT coalesce((SELECT retry_first FROM sys_article_job WHERE kind='incremental'
                        ORDER BY update_time DESC,id DESC LIMIT 1),true)
                    """, ct);
                var locked = incremental
                    ? await TakeFairAsync(db, batch.Limit, retryFirst, ct)
                    : await db.QueryToListAsync(r => r.GetInt64(0), Candidates + OrderAndLock +
                        (batch.From.HasValue ? "" : " SKIP LOCKED"), ct, Parameters());
                List<Input> rows = [];
                if (locked.Count > 0)
                {
                    // 详情锁不刷新联表快照。重放可能等锁，跳锁增量也可能恰逢另一事务提交。
                    // 重新核对同版失败次数与增量资格，只处理本批已锁定的行，保留原选取顺序。
                    var current = await db.QueryToListAsync(r => new Input(r.GetInt64(0),
                        r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2), r.GetDateTime(3)),
                        (incremental ? Incremental : Candidates) + " AND d.id=ANY(@locked::bigint[])", ct,
                        [.. ArticleInputs.Parameters(), new DataParameter("start", batch.From),
                            new DataParameter("finish", batch.To), new DataParameter("locked", locked.ToArray())]);
                    var byId = current.ToDictionary(row => row.Id);
                    rows.AddRange(locked.Where(byId.ContainsKey).Select(id => byId[id]));
                }
                var failed = 0;
                var skipped = 0;
                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    if (row.Code is null)
                    {
                        skipped++;
                        continue;
                    }
                    var parser = parsers.Single(p => p.Code == row.Code);
                    var id = new DataParameter("id", row.Id);
                    var raw = await db.ExecuteAsync<byte[]>("SELECT raw FROM data_detail WHERE id=@id", ct, id);
                    var article = parser.Parse(raw);
                    writing = row;
                    if (incremental)
                    {
                        await db.ExecuteAsync("SAVEPOINT article_write", ct);
                    }
                    try
                    {
                        await db.ExecuteAsync(Save, ct, id, new DataParameter("code", parser.Code),
                            new DataParameter("version", parser.Version), new DataParameter("title", article?.Title),
                            new DataParameter("body", article?.Body), new DataParameter("count", article is null ? row.Failures + 1 : 0));
                        if (article is null)
                        {
                            failed++;
                        }
                    }
                    catch (Npgsql.PostgresException ex) when (incremental && !ct.IsCancellationRequested &&
                        (ex.SqlState[..2] is "22" or "23" || ex.SqlState == "P0001"))
                    {
                        // 只识别结果写入明确返回的数据与约束拒绝。连接、超时、隔离表异常仍回滚整批。
                        await db.ExecuteAsync("ROLLBACK TO SAVEPOINT article_write", ct);
                        await db.ExecuteAsync(Isolate, ct, id, new DataParameter("code", parser.Code),
                            new DataParameter("version", parser.Version), new DataParameter("error", $"增量存储失败（{ex.SqlState}）"));
                        isolated ??= ex;
                        rejected++;
                        await db.ExecuteAsync("RELEASE SAVEPOINT article_write", ct);
                        continue;
                    }
                    if (incremental || queued)
                    {
                        await db.ExecuteAsync("DELETE FROM sys_article_fault WHERE detail_id=@id", ct, id);
                    }
                    if (incremental)
                    {
                        await db.ExecuteAsync("RELEASE SAVEPOINT article_write", ct);
                    }
                    writing = null;
                }
                var last = rows.LastOrDefault()?.Id ?? 0;
                var succeeded = rows.Count - failed - skipped - rejected;
                if (job is not null)
                {
                    await db.ExecuteAsync("""
                        UPDATE sys_article_job SET last_id=greatest(last_id,@last), update_time=clock_timestamp(),
                            last_progress_at=CASE WHEN @last>last_id THEN clock_timestamp() ELSE last_progress_at END,
                            succeeded=succeeded+@ok, failed=failed+@failed, skipped=coalesce(skipped,0)+@skipped,
                            storage_failures=0, storage_detail_id=NULL, storage_input_time=NULL, last_error=NULL, next_attempt_at=NULL,
                            status=CASE WHEN @done THEN 'completed' ELSE 'queued' END
                        WHERE id=@id
                        """, ct, new DataParameter("last", last), new DataParameter("ok", succeeded),
                        new DataParameter("skipped", skipped), new DataParameter("failed", failed), new DataParameter("done", rows.Count < batch.Limit || last >= job.To),
                        new DataParameter("id", job.Id));
                }
                if (incremental)
                {
                    // 待办数与实际选取复用相同的来源、版本、退避条件，未知来源不计入积压。
                    await db.ExecuteAsync("""
                        INSERT INTO sys_article_job(kind,status,last_id,succeeded,failed,pending_count,update_time,retry_first)
                        SELECT 'incremental','completed',@last,@ok,@failed,count(*),clock_timestamp(),@retryFirst FROM (
                        """ + Incremental + ") AS pending", ct,
                        [.. Parameters(), new DataParameter("retryFirst", retryFirst), new DataParameter("last", last), new DataParameter("ok", succeeded),
                            new DataParameter("failed", failed)]);
                    await db.ExecuteAsync("""
                        DELETE FROM sys_article_job WHERE id IN (
                            SELECT id FROM (
                                SELECT id,row_number() OVER(PARTITION BY kind ORDER BY update_time DESC,id DESC) AS rn
                                FROM sys_article_job WHERE status='completed'
                            ) AS history WHERE rn>100
                        )
                        """, ct);
                }
                // 提交结果不明时不能再记一次故障，交由下一轮按数据库中已提交的游标续做。
                job = null;
                await transaction.CommitAsync(ct);
                if (isolated is null)
                {
                    return (succeeded, failed, last, rows.Count);
                }
            }
            catch (Exception error) when (job is not null && !ct.IsCancellationRequested &&
                error is Npgsql.PostgresException or LinqToDBException or TimeoutException)
            {
                try
                {
                    await db.ExecuteAsync("ROLLBACK TO SAVEPOINT replay_batch", ct);
                    await db.ExecuteAsync("""
                        UPDATE sys_article_job SET storage_failures=storage_failures+1, update_time=clock_timestamp(),
                            storage_detail_id=@detail::bigint,storage_input_time=@input::timestamptz,
                            last_error=@error, status=CASE WHEN storage_failures>=4 THEN 'paused' ELSE 'queued' END,
                            next_attempt_at=CASE WHEN storage_failures<4
                                THEN clock_timestamp()+interval '5 seconds'*power(2,storage_failures) END
                        WHERE id=@id
                        """, ct, new DataParameter("id", job.Id),
                        new DataParameter("detail", writing?.Id),
                        new DataParameter("input", writing?.UpdatedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
                        new DataParameter("error", error is Npgsql.PostgresException pg
                            ? $"重放存储失败（{pg.SqlState}）" : "重放存储失败"));
                    await transaction.CommitAsync(ct);
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
                throw;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
            // 提交成功后再通知宿主，避免把已提交的心跳和健康结果当作未提交批次回滚。
            throw new KDbException(isolated, rejected);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or LinqToDBException or TimeoutException)
        {
            throw new KDbException(ex);
        }
    }
}
