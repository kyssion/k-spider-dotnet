using System.Collections.Frozen;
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
    // 独立命令不访问作业队列。周期重放推进区间游标，周期增量更新心跳，三者互斥。
    private enum BatchKind { Standalone, QueuedReplay, Incremental }

    // 无行可锁不等于没有待办。只有数据库明确返回空队列标记，心跳才可省去再次统计。
    private readonly record struct Selection(List<long> Ids, int NextLane = 0, bool QueueEmpty = false);
    private sealed record Replay(long Id, long From, long To, long Last);

    // 同花顺文章和快讯共用主机，必须按 SQL 匹配的解析器编码取用，不能按主机建索引。
    private static readonly FrozenDictionary<string, ArticleParser> Parsers =
        ArticleParser.All.ToFrozenDictionary(parser => parser.Code, StringComparer.Ordinal);

    private sealed record Input(long Id, string? Code, int Failures, DateTime UpdatedAt, string Address);
    private readonly DataOptions _options = new DataOptions().UsePostgreSQL(connection);

    // 只锁定主键，逐条加载大字段，避免把整批原始载荷同时放进内存。
    private static string CandidateQuery(string pairs) => $"""
        SELECT d.id,p.code,CASE WHEN {ArticleInputs.Current} THEN a.fail_count ELSE 0 END,d.update_time,a.id AS article_id,
            CASE WHEN {ArticleInputs.Current} THEN 1
                WHEN {ArticleInputs.SameSource} THEN 2 ELSE 0 END AS lane,
            CASE WHEN {ArticleInputs.Current} THEN a.next_retry_at ELSE d.update_time END AS ready_at,d.fetch_url
        FROM {pairs}
        {ArticleInputs.Join}
        -- 重放保留未匹配行。增量在外连接后排除它们，避免按稀疏主机匹配估算行数，逐篇回查文章。
        WHERE CASE WHEN @start::bigint IS NOT NULL THEN d.id BETWEEN @start AND @finish::bigint
            WHEN p.code IS NULL THEN false
            ELSE a.id IS NULL OR NOT {ArticleInputs.Current} OR a.next_retry_at<=now() END
        """;
    // 只隔离同一条已确认拒写的输入版本。独立命令不依赖作业表，其他重放仍按显式闭区间扫描。
    private static readonly string Exclusions = $"""

        AND NOT EXISTS (SELECT 1 FROM sys_article_fault f WHERE {ArticleInputs.ActiveFault}
            AND (f.next_attempt_at IS NULL OR f.next_attempt_at>now()))
        AND NOT EXISTS (SELECT 1 FROM sys_article_job blocked
            WHERE blocked.storage_failures>0 AND blocked.status IN ('queued','paused')
              AND blocked.storage_detail_id=d.id AND blocked.storage_input_time=d.update_time)
        """;
    // 区间重放、独立命令和锁后复核保留直接主键访问，避免每次复核都扫描全库。
    private static readonly string Candidates = CandidateQuery("data_detail d LEFT JOIN processed_article a ON a.detail_id=d.id");
    private static readonly string Incremental = Candidates + Exclusions;

    // 沿已有主键和唯一键归并。OFFSET 0 保留预筛边界，避免先为全库匹配解析器再丢掉绝大多数行。
    // 新增详情的外连接结果可为 NULL，只有明确匹配且不应重试的行可以提前排除。
    private static readonly string Scan = CandidateQuery($"""
        (
            SELECT d.id AS input_id,d.update_time AS input_time,d.fetch_url,d.adapter,d.exec_status,
                a.id,a.next_retry_at,a.source_url,a.fail_count,a.input_update_time,a.parser_code,a.parser_version,a.status
            FROM data_detail d LEFT JOIN processed_article a ON a.detail_id=d.id
            WHERE {ArticleInputs.NotDue} IS NOT TRUE
            ORDER BY d.id OFFSET 0
        ) a
        CROSS JOIN LATERAL (
            SELECT a.input_id AS id,a.input_time AS update_time,a.fetch_url,a.adapter,a.exec_status
        ) d
        """) + Exclusions;

    private const string OrderAndLock = """

        ORDER BY CASE WHEN @start::bigint IS NULL THEN d.update_time END,d.id
        LIMIT @limit FOR UPDATE OF d
        """;

    /// <summary>一次生成轻量候选。三类各自按需跳锁，再交替取用，避免持锁的队首占用份额。</summary>
    private static async Task<Selection> TakeFairAsync(
        DataConnection db, int limit, CancellationToken ct)
    {
        var first = await db.ExecuteAsync<int>("""
            SELECT coalesce((SELECT coalesce(next_lane,CASE WHEN retry_first THEN 0 ELSE 1 END)
                FROM sys_article_job WHERE kind='incremental' ORDER BY update_time DESC,id DESC LIMIT 1),0)
            """, ct);
        // 每类至多锁一个批量。先锁详情，再核对结果与故障行，避免删除旧故障时连带阻塞整批。
        // 仅真正没有候选才返回空标记。全部受锁时仍须统计原待办。
        var sql = $"""
            WITH work AS MATERIALIZED ({Scan}), available AS (
                SELECT picked.id,l.lane,row_number() OVER (PARTITION BY l.lane ORDER BY picked.ready_at,picked.id) AS rank
                FROM (VALUES(0),(1),(2)) l(lane) CROSS JOIN LATERAL (
                    WITH locked AS MATERIALIZED (
                        SELECT w.id,w.article_id,w.ready_at FROM work w JOIN data_detail d ON d.id=w.id
                        WHERE w.lane=l.lane ORDER BY w.ready_at,w.id FOR UPDATE OF d SKIP LOCKED
                    )
                    SELECT id,ready_at FROM locked q
                    WHERE (q.article_id IS NULL OR EXISTS (
                        SELECT FROM processed_article a WHERE a.id=q.article_id FOR NO KEY UPDATE SKIP LOCKED))
                      AND (NOT EXISTS (SELECT FROM sys_article_fault f WHERE f.detail_id=q.id)
                        OR EXISTS (SELECT FROM sys_article_fault f WHERE f.detail_id=q.id FOR UPDATE SKIP LOCKED))
                    LIMIT @limit
                ) picked
            )
            SELECT id,lane FROM (
                SELECT id,lane,rank FROM available
                UNION ALL SELECT NULL::bigint,-1,0 WHERE NOT EXISTS(SELECT FROM work)
            ) result ORDER BY rank,(lane+3-@first)%3 LIMIT @limit
            """;
        var rows = await db.QueryToListAsync(r => (Id: r.IsDBNull(0) ? 0L : r.GetInt64(0), Lane: r.GetInt32(1)), sql, ct,
            [.. ArticleInputs.Parameters(), new DataParameter("start", (long?)null), new DataParameter("finish", (long?)null),
                new DataParameter("first", first), new DataParameter("limit", limit)]);
        if (rows.Count == 0 || rows[0].Lane < 0)
        {
            return new Selection([], first, QueueEmpty: rows.Count != 0);
        }
        return new Selection(rows.ConvertAll(row => row.Id), (rows[^1].Lane + 1) % 3);
    }

    // 空队列使用本轮候选快照。其他周期在写入后复核，避免误减受锁、退避或换版项。
    private static string Heartbeat(bool empty)
    {
        var remaining = empty ? "SELECT 0 AS lane, NULL::timestamptz AS ready_at WHERE false" : Scan;
        return $"""
            WITH previous AS (
                SELECT upgrade_since,last_success_at FROM sys_article_job WHERE kind='incremental'
                ORDER BY update_time DESC,id DESC LIMIT 1
            ), counts AS (
                SELECT count(*) FILTER(WHERE lane=0) fresh,count(*) FILTER(WHERE lane=1) retries,
                    count(*) FILTER(WHERE lane=2) upgrades,min(ready_at) FILTER(WHERE lane<>2) oldest
                FROM ({remaining}) pending
            ), summary AS (
                SELECT counts.*,last_success_at,
                    CASE WHEN upgrades>0 THEN coalesce(upgrade_since,statement_timestamp()) END AS since
                FROM counts LEFT JOIN previous ON true
            )
            INSERT INTO sys_article_job(kind,status,last_id,succeeded,failed,pending_count,update_time,retry_first,
                next_lane,fresh_pending,upgrade_pending,retry_pending,oldest_ready_at,upgrade_since,last_success_at)
            SELECT 'incremental','completed',@last,@ok,@failed,fresh+retries+upgrades,statement_timestamp(),@retryFirst,
                @next,fresh,upgrades,retries,least(oldest,since),since,
                CASE WHEN @ok>0 THEN statement_timestamp() ELSE last_success_at END FROM summary
            """;
    }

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
    internal async Task RunCycleAsync(int limit, CancellationToken ct)
    {
        var batch = new BatchOptions(limit, null, null);
        try
        {
            await RunBatchAsync(batch, BatchKind.QueuedReplay, ct);
        }
        catch (KDbException)
        {
            // 旧区间的约束冲突不能阻塞新文章。保留原异常让宿主记录重放失败。
            await RunBatchAsync(batch, BatchKind.Incremental, ct);
            throw;
        }
        await RunBatchAsync(batch, BatchKind.Incremental, ct);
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

    /// <summary>区间重放不能跳过锁定行，否则游标前进后将永远遗漏该行。无区间的独立命令可在下批补做。</summary>
    private static async Task<Selection> SelectAsync(DataConnection db, BatchOptions batch, BatchKind kind, CancellationToken ct)
    {
        if (kind == BatchKind.Incremental)
        {
            return await TakeFairAsync(db, batch.Limit, ct);
        }
        var sql = Candidates + OrderAndLock + (batch.From.HasValue ? "" : " SKIP LOCKED");
        var ids = await db.QueryToListAsync(r => r.GetInt64(0), sql, ct, BatchParameters(batch));
        return new Selection(ids);
    }

    private static DataParameter[] BatchParameters(BatchOptions batch) =>
    [
        .. ArticleInputs.Parameters(),
        new DataParameter("limit", batch.Limit), new DataParameter("start", batch.From),
        new DataParameter("finish", batch.To),
    ];

    /// <summary>详情锁不会刷新联表快照。锁后复核同版失败次数与处理资格，并还原选取顺序。</summary>
    private static async Task<List<Input>> ReadLockedAsync(DataConnection db, BatchOptions batch,
        List<long> locked, BatchKind kind, CancellationToken ct)
    {
        if (locked.Count == 0)
        {
            return [];
        }

        var query = kind == BatchKind.Incremental ? Incremental : Candidates;
        var current = await db.QueryToListAsync(r => new Input(r.GetInt64(0),
            r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2), r.GetDateTime(3), r.GetString(7)),
            query + " AND d.id=ANY(@locked::bigint[])", ct,
            [.. ArticleInputs.Parameters(), new DataParameter("start", batch.From),
                new DataParameter("finish", batch.To), new DataParameter("locked", locked.ToArray())]);

        // ANY 不保证结果顺序，增量的轮转顺序和重放的主键顺序均以加锁时为准。
        var byId = current.ToDictionary(row => row.Id);
        var rows = new List<Input>(current.Count);
        foreach (var id in locked)
        {
            if (byId.TryGetValue(id, out var row))
            {
                rows.Add(row);
            }
        }
        return rows;
    }

    /// <summary>只在单次事务内使用。扫描数包含跳过和隔离的行，重放游标不能只按成功数推进。</summary>
    private sealed class BatchProgress
    {
        internal int Scanned { get; set; }
        internal long LastId { get; set; }
        internal int Skipped { get; set; }
        internal int Failed { get; set; }
        internal int Rejected { get; set; }
        internal int Succeeded => Scanned - Skipped - Failed - Rejected;

        // 只在写入期间保留当前输入，重放失败时凭编号和版本阻止增量误接手。
        internal Input? Writing { get; set; }
        // 增量隔离后仍要提交健康结果。第一次拒写的原因留到提交成功后报告。
        internal Npgsql.PostgresException? FirstRejection { get; set; }
    }

    /// <summary>作业游标与文章在同一事务提交。增量只隔离明确拒写的单行，重放失败则回退整批。</summary>
    private async Task<(int Succeeded, int Failed, long LastId, int Scanned)> RunBatchAsync(
        BatchOptions batch, BatchKind kind, CancellationToken ct)
    {
        try
        {
            await using var db = new DataConnection(_options);
            await using var transaction = await db.BeginTransactionAsync(ct);
            Replay? job = null;
            var progress = new BatchProgress();
            try
            {
                if (kind == BatchKind.QueuedReplay)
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
                var selection = await SelectAsync(db, batch, kind, ct);
                var rows = await ReadLockedAsync(db, batch, selection.Ids, kind, ct);
                await WriteRowsAsync(db, rows, kind, progress, ct);
                if (job is not null)
                {
                    await AdvanceReplayAsync(db, job, batch.Limit, progress, ct);
                }
                else if (kind == BatchKind.Incremental)
                {
                    await SaveHeartbeatAsync(db, batch, selection, progress, ct);
                }
                // 提交结果不明时不能再记一次故障，交由下一轮按数据库中已提交的游标续做。
                job = null;
                await transaction.CommitAsync(ct);
                if (progress.FirstRejection is null)
                {
                    return (progress.Succeeded, progress.Failed, progress.LastId, progress.Scanned);
                }
            }
            catch (Exception error) when (job is not null && !ct.IsCancellationRequested &&
                error is Npgsql.PostgresException or LinqToDBException or TimeoutException)
            {
                try
                {
                    await RecordReplayFailureAsync(db, job, progress.Writing, error, ct);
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
            throw new KDbException(progress.FirstRejection, progress.Rejected);
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or LinqToDBException or TimeoutException)
        {
            throw new KDbException(ex);
        }
    }

    /// <summary>逐篇读取原文。解析失败计入内容退避，存储拒写走独立保存点，二者不能重复计数。</summary>
    private static async Task WriteRowsAsync(DataConnection db, List<Input> rows, BatchKind kind,
        BatchProgress progress, CancellationToken ct)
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
                await db.ExecuteAsync("ROLLBACK TO SAVEPOINT article_write", ct);
                await db.ExecuteAsync(Isolate, ct, id, new DataParameter("code", parser.Code),
                    new DataParameter("version", parser.Version), new DataParameter("error", $"增量存储失败（{ex.SqlState}）"));
                progress.FirstRejection ??= ex;
                progress.Rejected++;
                await db.ExecuteAsync("RELEASE SAVEPOINT article_write", ct);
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

    /// <summary>未读满或到达闭区间末端表示扫描完成，内容失败仍随本批累计。</summary>
    private static async Task AdvanceReplayAsync(DataConnection db, Replay job, int limit, BatchProgress progress, CancellationToken ct)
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
            new DataParameter("done", progress.Scanned < limit || progress.LastId >= job.To),
            new DataParameter("id", job.Id));
    }

    /// <summary>仅撤销本批文章写入，保留作业锁，在同一事务登记故障与退避位置。</summary>
    private static async Task RecordReplayFailureAsync(DataConnection db, Replay job, Input? writing, Exception error, CancellationToken ct)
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
    }

    /// <summary>保存本次轮转位置和积压快照。兼容旧心跳的 retry_first 与 next_lane 一起写入。</summary>
    private static async Task SaveHeartbeatAsync(DataConnection db, BatchOptions batch, Selection selection,
        BatchProgress progress, CancellationToken ct)
    {
        await db.ExecuteAsync(Heartbeat(selection.QueueEmpty), ct,
            [.. BatchParameters(batch), new DataParameter("retryFirst", selection.NextLane == 2),
                new DataParameter("next", selection.NextLane), new DataParameter("last", progress.LastId),
                new DataParameter("ok", progress.Succeeded), new DataParameter("failed", progress.Failed)]);
        // 清理受锁行留到下一次心跳，不能为历史回收撤销本轮健康结果。
        await db.ExecuteAsync("""
            WITH history AS (
                SELECT id,row_number() OVER(PARTITION BY kind ORDER BY update_time DESC,id DESC) AS rn
                FROM sys_article_job WHERE status='completed'
            )
            DELETE FROM sys_article_job WHERE id IN (
                SELECT j.id FROM sys_article_job j JOIN history h USING(id)
                WHERE h.rn>100 FOR UPDATE OF j SKIP LOCKED
            )
            """, ct);
    }
}
