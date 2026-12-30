using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Process;

/// <summary>在调用方事务中选取加工输入、复核持锁行并统计剩余待办。领取和心跳必须使用相同的候选判据。</summary>
internal static class ArticleQueue
{
    /// <summary>锁后复核得到的输入版本。未匹配解析器的重放行也要参与游标推进。</summary>
    internal sealed record Input(long Id, string? Code, int Failures, DateTime UpdatedAt, string Address);

    /// <summary>本批的输入与轮转位置。空队列标记来自加锁前的扫描，不能仅凭返回行数推断。</summary>
    internal readonly record struct Batch(List<Input> Rows, int NextLane, bool QueueEmpty);

    // 无行可锁不等于没有待办。只有数据库明确返回空队列标记，心跳才可省去再次统计。
    private readonly record struct Selection(List<long> Ids, int NextLane = 0, bool QueueEmpty = false);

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

    /// <summary>先锁定候选编号再用新快照复核，避免调用方按加锁前的旧失败次数写入。</summary>
    internal static async Task<Batch> TakeAsync(DataConnection db, BatchOptions batch, bool incremental, CancellationToken ct)
    {
        var selection = incremental
            ? await TakeFairAsync(db, batch.Limit, ct)
            : await SelectOrderedAsync(db, batch, ct);
        var rows = await ReadLockedAsync(db, batch, selection.Ids, incremental, ct);
        return new Batch(rows, selection.NextLane, selection.QueueEmpty);
    }

    /// <summary>区间重放不能跳过锁定行，否则游标前进后将永远遗漏该行。无区间的独立命令可在下批补做。</summary>
    private static async Task<Selection> SelectOrderedAsync(DataConnection db, BatchOptions batch, CancellationToken ct)
    {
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
        List<long> locked, bool incremental, CancellationToken ct)
    {
        if (locked.Count == 0)
        {
            return [];
        }

        var query = incremental ? Incremental : Candidates;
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

    /// <summary>保存本次轮转位置和积压快照。兼容旧心跳的 retry_first 与 next_lane 一起写入。</summary>
    internal static async Task SaveHeartbeatAsync(DataConnection db, BatchOptions batch, Batch selection,
        long lastId, int succeeded, int failed, CancellationToken ct)
    {
        await db.ExecuteAsync(Heartbeat(selection.QueueEmpty), ct,
            [.. BatchParameters(batch), new DataParameter("retryFirst", selection.NextLane == 2),
                new DataParameter("next", selection.NextLane), new DataParameter("last", lastId),
                new DataParameter("ok", succeeded), new DataParameter("failed", failed)]);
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
