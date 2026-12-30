using System.Data;
using KSpider.Admin.Repository.Models;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>读取当前运行快照和按需文章质量。聚合查询在库内完成，查询次数不随渠道数量增长。</summary>
internal sealed partial class PostgresOperationsRepository(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    /// <summary>同一连接依次读取聚合、在途任务和主机等待，单连接池也能完成巡检。</summary>
    internal Task<OperationsMetrics> ReadAsync(int failureThreshold, int staleHours, int inactivitySeconds, bool preview,
        CancellationToken ct) => ExecuteAsync(async db =>
    {
        var metrics = await ReadMetricsAsync(db, failureThreshold, staleHours, inactivitySeconds, preview, ct);
        var (invalid, conflicts) = await ReadTaskIssuesAsync(db, ct);
        var waits = await PostgresOperationsRecovery.ReadHostWaitsAsync(db, ct);
        return metrics with { InvalidTasks = invalid, Conflicts = conflicts, HostWaits = waits };
    }, ct);

    /// <summary>异常快照与同渠道冲突共用一次读取，不能将两次观察到的任务代次混在一起。</summary>
    private static async Task<(long[] Invalid, (long Channel, long[] Ids)[] Conflicts)> ReadTaskIssuesAsync(
        DataConnection db, CancellationToken ct)
    {
        // 非终态快照与对账使用相同的校验路径，损坏任务仍可按编号人工取消。
        var active = await db.QueryToListAsync(r => (Id: r.GetInt64(0), Detail: r.GetString(1), Extra: r.GetString(2),
            Node: r.GetGuid(3), Type: r.GetString(4)), """
            SELECT id,task_detail::text,extra::text,node_id,task_type FROM sys_task
            WHERE status IN ('pushing','pushed','running','push_failed','run_failed') ORDER BY id
            """, ct);
        var invalid = active.Where(t => Tasks.TaskDetail.ReadForDispatch(t.Detail) is null ||
            Tasks.TaskDetail.ReadDispatchIdentity(t.Extra) is null || t.Node == Guid.Empty ||
            t.Type != Tasks.TaskTypes.ChannelRound).Select(t => t.Id).ToArray();

        var conflicts = active.GroupBy(t => Tasks.TaskDetail.ChannelOf(t.Detail))
            .Where(g => g.Key > 0 && g.Count() > 1).Select(g => (g.Key, g.Select(t => t.Id).ToArray())).ToArray();
        return (invalid, conflicts);
    }

    // 两个时间点相减后用经过时长比较，严格超过每 24 小时才到期。
    // 不按日历从时间点倒推，避免夏令时改变一天的长度，也避免逐行转 numeric。
    private const string Expired = """
        @preview AND c.retention_days IS NOT NULL
        AND now()-s.create_time>make_interval(days=>c.retention_days)
        """;

    /// <summary>全局文章状态、最近成功和到期影响复用同一次详情扫描，不跨请求缓存。</summary>
    private static async Task<OperationsMetrics> ReadMetricsAsync(DataConnection db, int failureThreshold,
        int staleHours, int inactivitySeconds, bool preview, CancellationToken ct)
    {
        OperationsMetrics? summary = null;
        var channels = await db.QueryToListAsync(r =>
        {
            summary ??= ReadSummary(r);
            return r.IsDBNull("channel_id") ? null : ReadChannel(r, summary.Now, staleHours);
        }, $$"""
            WITH expired AS (
                SELECT s.id,s.channel_id FROM data_source s JOIN channel c ON c.id=s.channel_id WHERE {{Expired}}
            ), facts AS (
                -- 每份详情至多一篇文章。分别保留详情渠道与到期资源渠道，预览包括失败和未适配的详情。
                SELECT d.channel_id,e.channel_id AS expired_id,count(*) AS details,count(a.detail_id) AS articles,
                    max(d.update_time) FILTER (WHERE d.exec_status='success') AS written,
                    max(d.create_time) FILTER (WHERE d.exec_status='success') AS added,
                    count(*) FILTER (WHERE a.status='failed' AND {{ArticleInputs.Current}}) AS failed,
                    count(*) FILTER (WHERE p.code IS NOT NULL AND {{ArticleInputs.Current}} IS NOT TRUE) AS waiting,
                    count(*) FILTER (WHERE p.code IS NULL AND d.exec_status='success') AS unsupported
                -- 先沿详情主键与文章唯一键归并，再关联到期资源。只投影匹配所需列，避免为整库文章分批建哈希。
                FROM data_detail d LEFT JOIN (
                    SELECT detail_id,status,input_update_time,source_url,parser_code,parser_version
                    FROM processed_article ORDER BY detail_id
                ) a ON a.detail_id=d.id
                LEFT JOIN expired e ON e.id=d.source_id
                {{ArticleInputs.Join}}
                GROUP BY d.channel_id,e.channel_id
            ), articles AS (
                SELECT coalesce(sum(failed),0)::bigint AS failed,coalesce(sum(waiting),0)::bigint AS waiting,
                    coalesce(sum(unsupported),0)::bigint AS unsupported FROM facts
            ), jobs AS (
                SELECT count(*) FILTER (WHERE status='queued') AS queued,
                    count(*) FILTER (WHERE status='paused') AS paused,
                    count(*) FILTER (WHERE status='queued' AND storage_failures>0) AS retrying,
                    min(create_time) FILTER (WHERE status='queued') AS oldest
                FROM sys_article_job WHERE kind='replay'
            ), ready AS (
                -- 不让刚完成的增量巡检或其他重放的进度掩盖停滞作业。
                SELECT id,last_id,last_progress_at,greatest(create_time,last_progress_at,resumed_at,next_attempt_at) AS since
                FROM sys_article_job WHERE kind='replay' AND status='queued'
                  AND (next_attempt_at IS NULL OR next_attempt_at<=now())
                ORDER BY since,id LIMIT 1
            ), summary AS (
                SELECT now() AS sample_time,j.update_time AS last_cycle_at,j.pending_count,a.failed,
                    q.queued,q.paused,q.retrying,q.oldest AS oldest_queued_at,a.waiting,a.unsupported,
                    (SELECT count(*) {{PostgresArticleRepository.CurrentFaults}}) AS article_faults,
                    (SELECT count(*) {{PostgresOperationsRecovery.CurrentFaults}}) AS detail_faults,
                    r.id AS ready_id,r.last_id,r.last_progress_at,r.since AS ready_since,
                    j.fresh_pending,j.upgrade_pending,j.retry_pending,j.oldest_ready_at,j.upgrade_since,j.last_success_at
                FROM articles a CROSS JOIN jobs q LEFT JOIN ready r ON true LEFT JOIN (
                    SELECT update_time,pending_count,fresh_pending,upgrade_pending,retry_pending,
                        oldest_ready_at,upgrade_since,last_success_at FROM sys_article_job WHERE kind='incremental'
                    ORDER BY update_time DESC,id DESC LIMIT 1
                ) j ON true
            ), recent AS (
                SELECT id,task_detail->>'channel_id' AS channel_id,status,create_time,update_time,left(extra->>'last_error',512) AS error,
                    row_number() OVER(PARTITION BY task_detail->>'channel_id' ORDER BY create_time DESC,id DESC) AS rn
                FROM sys_task
            ), rounds AS (
                SELECT channel_id,max(create_time) AS attempted,
                    max(update_time) FILTER (WHERE status='success') AS last_success,
                    count(*) FILTER (WHERE rn<=@threshold AND status IN ('run_failed','push_failed','abandoned'))=@threshold AS repeated,
                    min(id) FILTER (WHERE status IN ('pushing','pushed','running','push_failed','run_failed')
                        AND update_time<now()-make_interval(secs=>@inactive)) AS inactive,
                    max(id) FILTER (WHERE rn=1 AND status='abandoned') AS abandoned
                FROM recent GROUP BY channel_id
            ), ranked_reports AS (
                SELECT task_detail->>'channel_id' AS channel_id,id,extra,
                    row_number() OVER(PARTITION BY task_detail->>'channel_id' ORDER BY create_time DESC,id DESC) AS rn
                FROM sys_task WHERE (extra ? 'discovered' OR extra ? 'failed_page' OR extra ? 'list_stop_reason') AND task_type='channel_round'
            ), reports AS (
                -- 首次未触顶的报告截断连续次数。旧报告没有标志，不能算作触顶。
                SELECT channel_id,id,extra,rn,coalesce(
                    min(rn) FILTER (WHERE extra->>'discovery_limit_hit' IS DISTINCT FROM 'true')
                        OVER (PARTITION BY channel_id)-1,
                    count(*) OVER (PARTITION BY channel_id)) AS streak
                FROM ranked_reports
            ), history AS (
                -- 首次发现与最近尝试要保留成功行。另两项分别匹配等待和待办的部分索引。
                SELECT s.channel_id,max(s.update_time) AS updated,min(s.create_time) AS first,
                    count(*) FILTER (WHERE {{Expired}}) AS sources
                FROM data_source s LEFT JOIN channel c ON c.id=s.channel_id GROUP BY s.channel_id
            ), waits AS (
                SELECT channel_id,count(*) AS blocked FROM data_source WHERE extra ? 'wait_host' GROUP BY channel_id
            ), freshness AS (
                SELECT channel_id,count(*) AS pending,min(coalesce(pending_since,create_time)) AS oldest_pending,
                    count(*) FILTER (WHERE due IS FALSE AND NOT bad_count) AS retrying,
                    count(*) FILTER (WHERE bad_count) AS invalid_count,
                    min(id) FILTER (WHERE bad_count) AS invalid_count_id,
                    count(*) FILTER (WHERE due IS NULL) AS invalid,
                    min(id) FILTER (WHERE due IS NULL) AS invalid_id
                FROM (SELECT s.id,s.channel_id,s.create_time,s.pending_since,
                        ({{DetailInputs.FailureCount}}) IS NULL AS bad_count,{{DetailInputs.RetryDue("now()")}} AS due
                    FROM data_source s WHERE s.exec_status<>'success') classified
                GROUP BY channel_id
            ), success AS (
                SELECT channel_id,max(written) AS written,max(added) AS added FROM facts GROUP BY channel_id
            ), expiry AS (
                SELECT expired_id,sum(details)::bigint AS details,sum(articles)::bigint AS articles
                FROM facts WHERE expired_id IS NOT NULL GROUP BY expired_id
            ), channels AS (
                SELECT c.id AS channel_id,c.channel_name,h.updated AS last_source_at,c.retention_days,
                    coalesce(h.sources,0) AS expired_sources,coalesce(e.details,0) AS affected_details,
                    coalesce(e.articles,0) AS affected_articles,
                    CASE WHEN c.status='active' THEN c.schedule::text END AS active_schedule,
                    coalesce(s.written,least(c.create_time,h.first)) AS write_baseline,
                    c.status='active' AND coalesce(r.repeated,false) AS repeated_failure,
                    greatest(h.updated,r.attempted,l.last_run_at) AS last_attempt_at,
                    s.written AS last_written_at,s.added AS last_added_at,r.inactive,r.abandoned,r.last_success,
                    coalesce(f.pending,0) AS pending_details,coalesce(w.blocked,0) AS blocked_details,
                    coalesce(s.added,least(c.create_time,h.first)) AS add_baseline,b.id AS report_task_id,
                    CASE WHEN b.extra->>'discovered' ~ '^[0-9]{1,18}$' THEN (b.extra->>'discovered')::bigint ELSE 0 END AS discovered,
                    CASE WHEN b.extra->>'unique_links' ~ '^[0-9]{1,18}$' THEN (b.extra->>'unique_links')::bigint ELSE 0 END AS unique_links,
                    CASE WHEN b.extra->>'listed' ~ '^[0-9]{1,18}$' THEN (b.extra->>'listed')::bigint ELSE 0 END AS listed,
                    CASE WHEN b.extra->>'added' ~ '^[0-9]{1,18}$' THEN (b.extra->>'added')::bigint ELSE 0 END AS added,
                    CASE WHEN b.extra->>'updated' ~ '^[0-9]{1,18}$' THEN (b.extra->>'updated')::bigint ELSE 0 END AS updated,
                    CASE WHEN b.extra->>'unlisted' ~ '^[0-9]{1,18}$' THEN (b.extra->>'unlisted')::bigint ELSE 0 END AS unlisted,
                    coalesce(b.extra->>'scan_capped'='true',false) AS scan_capped,
                    coalesce(b.streak,0) AS discovery_limit_streak,f.oldest_pending,
                    CASE WHEN b.extra->>'completed_pages' ~ '^[0-9]{1,9}$' THEN (b.extra->>'completed_pages')::int END AS completed_pages,
                    CASE WHEN b.extra->>'failed_page' ~ '^[0-9]{1,9}$' THEN (b.extra->>'failed_page')::int END AS failed_page,
                    CASE WHEN jsonb_typeof(b.extra->'list_complete')='boolean' THEN (b.extra->>'list_complete')::boolean END AS list_complete,
                    CASE WHEN b.extra->>'list_stop_reason' IN ('completed','scan_limit','read_error','parse_error','write_error','unknown')
                        THEN b.extra->>'list_stop_reason' END AS list_stop_reason,
                    latest.id AS latest_task_id,latest.status AS latest_status,latest.error AS latest_error,
                    latest.create_time AS latest_task_at,coalesce(f.retrying,0) AS retrying_details,
                    coalesce(iso.total,0) AS isolated_details,coalesce(f.invalid,0) AS invalid_retry_details,
                    f.invalid_id,coalesce(f.invalid_count,0) AS invalid_failure_count_details,f.invalid_count_id
                FROM channel c LEFT JOIN history h ON h.channel_id=c.id LEFT JOIN waits w ON w.channel_id=c.id
                LEFT JOIN freshness f ON f.channel_id=c.id LEFT JOIN expiry e ON e.expired_id=c.id
                LEFT JOIN success s ON s.channel_id=c.id LEFT JOIN rounds r ON r.channel_id=c.id::text
                LEFT JOIN sys_channel_schedule l ON l.channel_id=c.id
                LEFT JOIN recent latest ON latest.channel_id=c.id::text AND latest.rn=1
                LEFT JOIN (SELECT s.channel_id,count(*) AS total {{PostgresOperationsRecovery.CurrentFaults}} GROUP BY s.channel_id) iso ON iso.channel_id=c.id
                LEFT JOIN reports b ON b.channel_id=c.id::text AND b.rn=1
            )
            SELECT c.*,m.* FROM summary m LEFT JOIN channels c ON true ORDER BY c.channel_id
            """, ct, [.. ArticleInputs.Parameters(), Parameter("threshold", failureThreshold),
                Parameter("inactive", inactivitySeconds), Parameter("preview", preview)]);
        if (summary is null)
        {
            throw new InvalidOperationException("运行保障缺少汇总行");
        }
        return summary with { Channels = channels.OfType<ChannelHealth>().ToArray() };
    }

    /// <summary>资源与详情分别聚合，避免一对多放大计数。样例按最小详情号回查同一行，整条语句共用快照。</summary>
    internal Task<List<ChannelArticleQuality>> ArticleQualityAsync(CancellationToken ct) =>
        ExecuteAsync(db => db.QueryToListAsync(r => new ChannelArticleQuality(
            r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6),
            r.GetInt64(7), r.GetInt64(8), r.IsDBNull(9) ? null : r.GetInt64(9),
            r.IsDBNull(10) ? null : r.GetInt64(10), r.IsDBNull(11) ? null : r.GetInt64(11)), $$"""
            WITH sources AS (
                SELECT channel_id,count(*) AS total,count(*) FILTER (WHERE exec_status='failed') AS failed
                FROM data_source GROUP BY channel_id
            ), classified AS (
                SELECT d.channel_id,d.id,a.update_time-d.update_time AS elapsed,
                    CASE WHEN p.code IS NULL THEN 'unsupported'
                         WHEN {{ArticleInputs.Current}} IS NOT TRUE THEN 'waiting'
                         WHEN a.status='success' THEN 'readable' ELSE 'failed' END AS state
                FROM data_detail d
                LEFT JOIN processed_article a ON a.detail_id=d.id
                {{ArticleInputs.Join}}
                WHERE d.exec_status='success'
            ), counts AS (
                SELECT channel_id,count(*) AS total,
                    count(*) FILTER (WHERE state='readable') AS readable,
                    count(*) FILTER (WHERE state='failed') AS failed,
                    count(*) FILTER (WHERE state='waiting') AS waiting,
                    count(*) FILTER (WHERE state='unsupported') AS unsupported,
                    percentile_disc(0.95) WITHIN GROUP (ORDER BY (extract(epoch FROM elapsed)*1000)::bigint)
                        FILTER (WHERE state='readable' AND elapsed>=interval '0') AS p95,
                    min(id) FILTER (WHERE state<>'readable') AS sample
                FROM classified GROUP BY channel_id
            )
            SELECT c.id,c.channel_name,coalesce(s.total,0),coalesce(s.failed,0),coalesce(q.total,0),
                   coalesce(q.readable,0),coalesce(q.failed,0),coalesce(q.waiting,0),coalesce(q.unsupported,0),
                   q.p95,d.source_id,q.sample
            FROM channel c
            LEFT JOIN sources s ON s.channel_id=c.id
            LEFT JOIN counts q ON q.channel_id=c.id
            LEFT JOIN data_detail d ON d.id=q.sample
            ORDER BY c.id
            """, ct, ArticleInputs.Parameters()), ct);
}
