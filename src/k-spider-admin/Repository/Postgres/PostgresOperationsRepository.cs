using System.Globalization;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>启动自检发现结构缺失，仅携带预先登记的对象名，供宿主报告部署错误。</summary>
internal sealed class SchemaMismatchException(string names)
    : InvalidOperationException($"数据库必要表、列类型或唯一约束不匹配，请先执行基线：{names}");

/// <summary>用数据库时钟核对业务产出，避免宿主机时钟偏差触发错误告警。</summary>
internal sealed class PostgresOperationsRepository(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    internal sealed record Metrics(DateTime Now, DateTime? LastCycleAt, long? Pending, long Failed, long Queued,
        long Paused, long Retrying, DateTime? OldestQueuedAt, long Waiting, long Unsupported,
        IReadOnlyList<ChannelHealth> Channels, long Faults, IReadOnlyList<long> InvalidTasks, long DetailFaults,
        ReadyReplayView? OldestReadyReplay, IncrementalView? Incremental)
    {
        internal IReadOnlyList<HostWaitView> HostWaits { get; init; } = [];
        internal IReadOnlyList<(long Channel, long[] Ids)> Conflicts { get; init; } = [];
    }

    /// <summary>只写汇总。清理和插入原子执行，重复巡检保留同一时段首份样本。</summary>
    internal Task SampleAsync(OperationsView view, CancellationToken ct) =>
        ExecuteAsync(db => db.ExecuteAsync("""
            WITH expired AS (
                DELETE FROM sys_monitor_sample WHERE sampled_at < statement_timestamp() - interval '168 hours'
            )
            INSERT INTO sys_monitor_sample(bucket,sampled_at,alerts,online_nodes,running_tasks,pending,failed_articles,queued_jobs)
            VALUES (date_bin(interval '5 minutes',@sample::timestamptz,timestamptz 'epoch'),@sample::timestamptz,
                    @alerts,@online,@running,@pending::bigint,@failed,@queued)
            ON CONFLICT (bucket) DO NOTHING
            """, ct, // 显式携带 UTC 偏移，避免驱动按会话时区解释无时区参数。
            Parameter("sample", view.SampledAt.ToString("O", CultureInfo.InvariantCulture)), Parameter("alerts", view.Alerts.Count),
            Parameter("online", view.OnlineNodes), Parameter("running", view.RunningTasks), Parameter("pending", view.Pending),
            Parameter("failed", view.FailedArticles), Parameter("queued", view.QueuedJobs)), ct);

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

    /// <summary>先生成固定长度的时间轴，再按主键倒序取每段末样本，空段保留空值。</summary>
    internal Task<List<MonitorPoint>> TrendsAsync(bool weekly, CancellationToken ct) =>
        ExecuteAsync(db => db.QueryToListAsync(r => new MonitorPoint(GetDateTime(r, 0),
            r.IsDBNull(1) ? null : GetDateTime(r, 1), GetNullableInt32(r, 2), GetNullableInt32(r, 3),
            r.IsDBNull(4) ? null : r.GetInt64(4), r.IsDBNull(5) ? null : r.GetInt64(5),
            r.IsDBNull(6) ? null : r.GetInt64(6), r.IsDBNull(7) ? null : r.GetInt64(7)), """
            WITH period AS (SELECT make_interval(mins=>@minutes) AS step),
            timeline AS (
                SELECT date_bin(step,statement_timestamp(),timestamptz 'epoch') - n * step AS start_at,step
                FROM period CROSS JOIN generate_series(0,@count-1) AS n
            )
            SELECT t.start_at,s.sampled_at,s.alerts,s.online_nodes,s.running_tasks,s.pending,s.failed_articles,s.queued_jobs
            FROM timeline t LEFT JOIN LATERAL (
                SELECT * FROM sys_monitor_sample
                WHERE bucket>=t.start_at AND bucket<t.start_at+t.step AND sampled_at<=statement_timestamp()
                ORDER BY bucket DESC LIMIT 1
            ) s ON true ORDER BY t.start_at
            """, ct, Parameter("minutes", weekly ? 60 : 5), Parameter("count", weekly ? 168 : 288)), ct);

    // 查询与写入共用同一保护条件。若排队期间有迟到的补记或已经换代，UPDATE 会按最新行重新核对。
    private const string Reviewable = """
        lease_token IS NOT NULL AND lease_until<=statement_timestamp()
        AND (cooldown_until IS NULL OR cooldown_until<=statement_timestamp())
        """;

    /// <summary>仅解除核对过的占用。旧编号不能解除下一次请求，也不能缩短已知等待期限。</summary>
    internal Task<int> ResumeHostAsync(Guid id, CancellationToken ct) =>
        ExecuteAsync(db => db.ExecuteAsync($"""
            UPDATE sys_host_cooldown SET lease_token=NULL,lease_until=NULL,released_token=NULL,review_id=gen_random_uuid()
            WHERE review_id=@id AND {Reviewable}
            """, ct, Parameter("id", id)), ct);

    private const string CurrentFaults = "FROM sys_detail_fault f JOIN data_source s ON " + DetailInputs.Current;

    /// <summary>按稳定的隔离编号翻页，期间恢复其他条目不会跳过后续故障。</summary>
    internal Task<List<DetailFaultView>> DetailFaultsAsync(long after, CancellationToken ct) =>
        ExecuteAsync(db => db.QueryToListAsync(r => new DetailFaultView(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2),
            r.GetInt32(3), r.GetString(4), r.IsDBNull(5) ? null : GetDateTime(r, 5), GetDateTime(r, 6)), $"""
            SELECT f.id,f.source_id,s.channel_id,f.attempts,f.last_error,f.next_attempt_at,f.update_time
            {CurrentFaults} WHERE f.id>@after ORDER BY f.id LIMIT 100
            """, ct, Parameter("after", after)), ct);

    /// <summary>同一语句锁定并核对当前版本。仅撤销暂停，不改资源原文或内容重试状态。</summary>
    internal Task<int> ResumeDetailAsync(long id, CancellationToken ct) =>
        ExecuteAsync(db => db.ExecuteAsync($"""
            DELETE FROM sys_detail_fault WHERE id IN (
                SELECT f.id {CurrentFaults} WHERE f.id=@id AND f.next_attempt_at IS NULL FOR UPDATE OF s,f)
            """, ct, Parameter("id", id)), ct);

    private static readonly ChannelScheduleEvaluator Schedule = new();

    private static bool IsStale(string? json, DateTime now, DateTime baseline, int hours)
    {
        if (json is null)
        {
            return false;
        }
        try
        {
            // 在宽限截止时刻复用调度器的间隔、时区和夏令时判定。渠道编辑不能刷新采集基准。
            return Schedule.IsDue(ChannelSchedule.Parse(json), now.AddHours(-hours), baseline);
        }
        catch (FormatException)
        {
            // 非法历史配置不能使整页监控不可用，也不应掩盖没有产出的渠道。
            return baseline < now.AddHours(-hours);
        }
    }

    // 两个时间点相减后用经过时长比较，严格超过每 24 小时才到期。
    // 不按日历从时间点倒推，避免夏令时改变一天的长度，也避免逐行转 numeric。
    private const string Expired = """
        @preview AND c.retention_days IS NOT NULL
        AND now()-s.create_time>make_interval(days=>c.retention_days)
        """;

    // 渠道列之后是全局汇总。同一快照只读取一次，空渠道时保留左连接返回的汇总行。
    private static Metrics ReadSummary(System.Data.Common.DbDataReader r, int offset) =>
        new(GetDateTime(r, offset),
            r.IsDBNull(offset + 1) ? null : GetDateTime(r, offset + 1), r.IsDBNull(offset + 2) ? null : r.GetInt64(offset + 2), r.GetInt64(offset + 3),
            r.GetInt64(offset + 4), r.GetInt64(offset + 5), r.GetInt64(offset + 6), r.IsDBNull(offset + 7) ? null : GetDateTime(r, offset + 7),
            r.GetInt64(offset + 8), r.GetInt64(offset + 9), [], r.GetInt64(offset + 10), [], r.GetInt64(offset + 11),
            r.IsDBNull(offset + 12) ? null : new ReadyReplayView(r.GetInt64(offset + 12), r.GetInt64(offset + 13),
                r.IsDBNull(offset + 14) ? null : GetDateTime(r, offset + 14), GetDateTime(r, offset + 15)),
            r.IsDBNull(offset + 16) || r.IsDBNull(offset + 17) || r.IsDBNull(offset + 18) ? null : new IncrementalView(
                r.GetInt64(offset + 16), r.GetInt64(offset + 17), r.GetInt64(offset + 18), r.IsDBNull(offset + 19) ? null : GetDateTime(r, offset + 19),
                r.IsDBNull(offset + 20) ? null : GetDateTime(r, offset + 20), r.IsDBNull(offset + 21) ? null : GetDateTime(r, offset + 21)));

    /// <summary>全局文章状态、最近成功和到期影响复用同一次详情扫描，不跨请求缓存。</summary>
    internal Task<Metrics> ReadAsync(int failureThreshold, int staleHours, int inactivitySeconds, bool preview,
        CancellationToken ct) => ExecuteAsync(async db =>
    {
        Metrics? summary = null;
        var channels = await db.QueryToListAsync(r =>
        {
            summary ??= ReadSummary(r, r.GetOrdinal("sample_time"));
            if (r.IsDBNull(0))
            {
                return null;
            }
            return new ChannelHealth(r.GetInt64(0), r.GetString(1),
                r.IsDBNull(2) ? null : GetDateTime(r, 2), GetNullableInt32(r, 3), r.GetInt64(4), r.GetInt64(5),
                r.GetInt64(6), IsStale(GetNullableString(r, 7), summary.Now, GetDateTime(r, 8), staleHours), r.GetBoolean(9),
                r.IsDBNull(10) ? null : GetDateTime(r, 10), r.IsDBNull(11) ? null : GetDateTime(r, 11),
                r.IsDBNull(12) ? null : GetDateTime(r, 12), r.IsDBNull(13) ? null : r.GetInt64(13),
                r.IsDBNull(14) ? null : r.GetInt64(14), r.IsDBNull(15) ? null : GetDateTime(r, 15),
                r.GetInt64(16), r.GetInt64(17), IsStale(GetNullableString(r, 7), summary.Now, GetDateTime(r, 18), staleHours),
                r.IsDBNull(19) ? null : r.GetInt64(19), r.GetInt64(20), r.GetInt64(21), r.GetInt64(22), r.GetInt64(23), r.GetInt64(24),
                r.GetInt64(25), r.GetBoolean(26), r.GetInt64(27), r.IsDBNull(28) ? null : GetDateTime(r, 28),
                GetNullableInt32(r, 29), GetNullableInt32(r, 30), r.IsDBNull(31) ? null : r.GetBoolean(31), GetNullableString(r, 32),
                r.IsDBNull(33) ? null : r.GetInt64(33), GetNullableString(r, 34), GetNullableString(r, 35),
                r.IsDBNull(36) ? null : GetDateTime(r, 36), r.GetInt64(37), r.GetInt64(38), r.GetInt64(39),
                r.IsDBNull(40) ? null : r.GetInt64(40), r.GetInt64(41), r.IsDBNull(42) ? null : r.GetInt64(42))
            { Active = !r.IsDBNull(7) };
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
                SELECT now() AS sample_time,j.update_time,j.pending_count,a.failed,q.queued,q.paused,q.retrying,q.oldest,a.waiting,a.unsupported,
                    (SELECT count(*) {{PostgresArticleRepository.CurrentFaults}}),(SELECT count(*) {{CurrentFaults}}),
                    r.id,r.last_id,r.last_progress_at,r.since,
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
                SELECT c.id AS channel_id,c.channel_name,h.updated,c.retention_days,
                    coalesce(h.sources,0),coalesce(e.details,0),coalesce(e.articles,0),
                    CASE WHEN c.status='active' THEN c.schedule::text END,
                    coalesce(s.written,least(c.create_time,h.first)),c.status='active' AND coalesce(r.repeated,false),
                    greatest(h.updated,r.attempted,l.last_run_at),s.written,s.added,r.inactive,r.abandoned,r.last_success,
                    coalesce(f.pending,0),coalesce(w.blocked,0),coalesce(s.added,least(c.create_time,h.first)),b.id,
                    CASE WHEN b.extra->>'discovered' ~ '^[0-9]{1,18}$' THEN (b.extra->>'discovered')::bigint ELSE 0 END,
                    CASE WHEN b.extra->>'unique_links' ~ '^[0-9]{1,18}$' THEN (b.extra->>'unique_links')::bigint ELSE 0 END,
                    CASE WHEN b.extra->>'listed' ~ '^[0-9]{1,18}$' THEN (b.extra->>'listed')::bigint ELSE 0 END,
                    CASE WHEN b.extra->>'added' ~ '^[0-9]{1,18}$' THEN (b.extra->>'added')::bigint ELSE 0 END,
                    CASE WHEN b.extra->>'updated' ~ '^[0-9]{1,18}$' THEN (b.extra->>'updated')::bigint ELSE 0 END,
                    CASE WHEN b.extra->>'unlisted' ~ '^[0-9]{1,18}$' THEN (b.extra->>'unlisted')::bigint ELSE 0 END,
                    coalesce(b.extra->>'scan_capped'='true',false),coalesce(b.streak,0),f.oldest_pending,
                    CASE WHEN b.extra->>'completed_pages' ~ '^[0-9]{1,9}$' THEN (b.extra->>'completed_pages')::int END,
                    CASE WHEN b.extra->>'failed_page' ~ '^[0-9]{1,9}$' THEN (b.extra->>'failed_page')::int END,
                    CASE WHEN jsonb_typeof(b.extra->'list_complete')='boolean' THEN (b.extra->>'list_complete')::boolean END,
                    CASE WHEN b.extra->>'list_stop_reason' IN ('completed','scan_limit','read_error','parse_error','write_error','unknown')
                        THEN b.extra->>'list_stop_reason' END,
                    latest.id,latest.status,latest.error,latest.create_time,coalesce(f.retrying,0),coalesce(iso.total,0),
                    coalesce(f.invalid,0),f.invalid_id,coalesce(f.invalid_count,0),f.invalid_count_id
                FROM channel c LEFT JOIN history h ON h.channel_id=c.id LEFT JOIN waits w ON w.channel_id=c.id
                LEFT JOIN freshness f ON f.channel_id=c.id LEFT JOIN expiry e ON e.expired_id=c.id
                LEFT JOIN success s ON s.channel_id=c.id LEFT JOIN rounds r ON r.channel_id=c.id::text
                LEFT JOIN sys_channel_schedule l ON l.channel_id=c.id
                LEFT JOIN recent latest ON latest.channel_id=c.id::text AND latest.rn=1
                LEFT JOIN (SELECT s.channel_id,count(*) AS total {{CurrentFaults}} GROUP BY s.channel_id) iso ON iso.channel_id=c.id
                LEFT JOIN reports b ON b.channel_id=c.id::text AND b.rn=1
            )
            SELECT c.*,m.* FROM summary m LEFT JOIN channels c ON true ORDER BY c.channel_id
            """, ct, [.. ArticleInputs.Parameters(), Parameter("threshold", failureThreshold),
                Parameter("inactive", inactivitySeconds), Parameter("preview", preview)]);
        if (summary is null)
        {
            throw new InvalidOperationException("运行保障缺少汇总行");
        }

        // 非终态快照与对账使用相同的校验路径，损坏任务仍可按编号人工取消。
        var active = await db.QueryToListAsync(r => (Id: r.GetInt64(0), Detail: r.GetString(1), Extra: r.GetString(2),
            Node: r.GetGuid(3), Type: r.GetString(4)), """
            SELECT id,task_detail::text,extra::text,node_id,task_type FROM sys_task
            WHERE status IN ('pushing','pushed','running','push_failed','run_failed') ORDER BY id
            """, ct);
        var invalid = active.Where(t => Tasks.TaskDetail.ReadForDispatch(t.Detail) is null ||
            Tasks.TaskDetail.ReadDispatchIdentity(t.Extra) is null || t.Node == Guid.Empty ||
            t.Type != Tasks.TaskTypes.ChannelRound).Select(t => t.Id).ToArray();

        // 复用对账快照，避免告警与无效任务检查观察到不同代次。
        var conflicts = active.GroupBy(t => Tasks.TaskDetail.ChannelOf(t.Detail))
            .Where(g => g.Key > 0 && g.Count() > 1).Select(g => (g.Key, g.Select(t => t.Id).ToArray())).ToArray();
        var waits = await db.QueryToListAsync(r => new HostWaitView(r.GetString(0),
            r.IsDBNull(1) ? null : GetDateTime(r, 1), GetNullableString(r, 2),
            r.IsDBNull(3) ? null : GetDateTime(r, 3), r.IsDBNull(4) ? null : r.GetGuid(4)), $"""
            SELECT host,cooldown_until,last_error,lease_until,CASE WHEN {Reviewable} THEN review_id END
            FROM sys_host_cooldown WHERE cooldown_until>statement_timestamp() OR lease_until<=statement_timestamp()
            ORDER BY host
            """, ct);

        return summary with { Channels = channels.OfType<ChannelHealth>().ToArray(), InvalidTasks = invalid, HostWaits = waits, Conflicts = conflicts };
    }, ct);

    /// <summary>禁止在表或关键列缺失、冲突键不可用于 upsert 时启动，检查本身不改动结构。</summary>
    internal Task CheckSchemaAsync(CancellationToken ct) => ExecuteAsync(async db =>
    {
        var missing = await db.QueryToListAsync(r => r.GetString(0), """
            WITH required(name,keys) AS (VALUES
                ('channel_category','id'),('channel_category','path'),('channel','id'),('channel','category_id,channel_name'),
                ('crawler_adapter','id'),('crawler_adapter','code'),('data_source','id'),('data_detail','id'),
                ('processed_article','id'),('sys_node','id'),
                ('data_source','channel_id,record_key'),('data_detail','source_id,record_key'),
                ('processed_article','detail_id'),('sys_node','node_id'),('sys_task','id'),
                ('sys_channel_schedule','channel_id'),('sys_article_job','id'),('sys_article_job','request_id'),
                ('sys_article_fault','id'),('sys_article_fault','detail_id'),
                ('sys_detail_fault','id'),('sys_detail_fault','source_id'),('sys_host_cooldown','host'),
                ('sys_host_cooldown','review_id'),('sys_monitor_sample','bucket'))
            SELECT name FROM required r WHERE NOT EXISTS (
                SELECT 1 FROM pg_index i WHERE i.indrelid=to_regclass(r.name)
                  AND i.indisunique AND i.indisvalid AND i.indimmediate AND i.indpred IS NULL AND i.indexprs IS NULL
                  AND (SELECT string_agg(a.attname,',' ORDER BY k.ord)
                       FROM unnest(i.indkey) WITH ORDINALITY k(num,ord)
                       JOIN pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=k.num
                       WHERE k.ord<=i.indnkeyatts)=r.keys)
            UNION ALL
            SELECT t.name||'.'||split_part(spec,':',1) FROM (VALUES
                ('crawler_adapter','id:bigint code:text type:text name:text description:text parser_code:text create_time:timestamptz update_time:timestamptz'),
                ('channel_category','id:bigint parent_id:bigint name:text path:text sort_no:int status:text create_time:timestamptz update_time:timestamptz'),
                ('channel','id:bigint category_id:bigint channel_name:text source_adapter:text detail_adapter:text write_mode:text retention_days:int schedule:jsonb status:text extra:jsonb create_time:timestamptz update_time:timestamptz'),
                ('data_source','id:bigint pending_since:timestamptz retry_queued_at:timestamptz channel_id:bigint record_key:text adapter:text raw:bytea detail_adapter:text write_mode:text data_status:text exec_status:text extra:jsonb create_time:timestamptz update_time:timestamptz'),
                ('data_detail','id:bigint channel_id:bigint source_id:bigint record_key:text fetch_url:text adapter:text raw:bytea write_mode:text data_status:text exec_status:text extra:jsonb create_time:timestamptz update_time:timestamptz'),
                ('processed_article','id:bigint detail_id:bigint input_update_time:timestamptz parser_code:text parser_version:int source_url:text title:text body:text published_at:timestamptz status:text fail_count:int next_retry_at:timestamptz last_error:text create_time:timestamptz update_time:timestamptz'),
                ('sys_node','id:bigint node_id:uuid node_type:text status:text ip:text port:int device:jsonb extra:jsonb create_time:timestamptz update_time:timestamptz'),
                ('sys_task','id:bigint node_id:uuid task_type:text task_detail:jsonb status:text extra:jsonb create_time:timestamptz update_time:timestamptz'),
                ('sys_monitor_sample','bucket:timestamptz sampled_at:timestamptz alerts:int online_nodes:int running_tasks:bigint pending:bigint failed_articles:bigint queued_jobs:bigint'),
                ('sys_channel_schedule','channel_id:bigint last_run_at:timestamptz'),
                ('sys_detail_fault','id:bigint source_id:bigint input_hash:bytea attempts:int last_error:text next_attempt_at:timestamptz update_time:timestamptz'),
                ('sys_host_cooldown','host:text review_id:uuid released_token:uuid lease_token:uuid lease_until:timestamptz cooldown_until:timestamptz last_error:text'),
                ('sys_article_fault','id:bigint detail_id:bigint input_time:timestamptz parser_code:text parser_version:int attempts:int last_error:text next_attempt_at:timestamptz create_time:timestamptz update_time:timestamptz'),
                ('sys_article_job','id:bigint request_id:uuid next_lane:int fresh_pending:bigint upgrade_pending:bigint retry_pending:bigint oldest_ready_at:timestamptz upgrade_since:timestamptz last_success_at:timestamptz retry_first:bool last_progress_at:timestamptz resumed_at:timestamptz kind:text status:text from_id:bigint to_id:bigint last_id:bigint succeeded:bigint failed:bigint create_time:timestamptz update_time:timestamptz pending_count:bigint skipped:bigint storage_failures:int storage_detail_id:bigint storage_input_time:timestamptz next_attempt_at:timestamptz last_error:text')
            ) t(name,columns) CROSS JOIN LATERAL unnest(string_to_array(t.columns,' ')) AS spec
            WHERE NOT EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid=to_regclass(t.name)
                AND a.attname=split_part(spec,':',1) AND a.atttypid=split_part(spec,':',2)::regtype
                AND a.attnum>0 AND NOT a.attisdropped)
            """, ct);
        if (missing.Count > 0)
        {
            throw new SchemaMismatchException(string.Join('、', missing));
        }
        return 0;
    }, ct);
}
