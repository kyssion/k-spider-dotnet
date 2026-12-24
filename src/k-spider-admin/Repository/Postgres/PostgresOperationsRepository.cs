using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>用数据库时钟核对业务产出，避免宿主机时钟偏差触发错误告警。</summary>
internal sealed class PostgresOperationsRepository(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    internal sealed record Metrics(DateTime Now, DateTime? LastCycleAt, long? Pending, long Failed, long Queued,
        long Paused, long Retrying, DateTime? OldestQueuedAt, long Waiting, long Unsupported,
        IReadOnlyList<ChannelHealth> Channels);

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

    internal Task<Metrics> ReadAsync(int failureThreshold, int staleHours, int inactivitySeconds, bool preview,
        CancellationToken ct) => ExecuteAsync(async db =>
    {
        var summary = (await db.QueryToListAsync(r => new Metrics(GetDateTime(r, 0),
            r.IsDBNull(1) ? null : GetDateTime(r, 1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetInt64(3),
            r.GetInt64(4), r.GetInt64(5), r.GetInt64(6), r.IsDBNull(7) ? null : GetDateTime(r, 7),
            r.GetInt64(8), r.GetInt64(9), []), $"""
            WITH articles AS (
                SELECT count(*) FILTER (WHERE a.status='failed' AND {ArticleInputs.Current}) AS failed,
                    count(*) FILTER (WHERE p.code IS NOT NULL AND {ArticleInputs.Current} IS NOT TRUE) AS waiting,
                    count(*) FILTER (WHERE p.code IS NULL) AS unsupported
                FROM data_detail d LEFT JOIN processed_article a ON a.detail_id=d.id
                {ArticleInputs.Join}
                WHERE d.exec_status='success'
            ), jobs AS (
                SELECT count(*) FILTER (WHERE status='queued') AS queued,
                    count(*) FILTER (WHERE status='paused') AS paused,
                    count(*) FILTER (WHERE status='queued' AND storage_failures>0) AS retrying,
                    min(create_time) FILTER (WHERE status='queued') AS oldest
                FROM sys_article_job WHERE kind='replay'
            )
            SELECT now(),j.update_time,j.pending_count,a.failed,q.queued,q.paused,q.retrying,q.oldest,a.waiting,a.unsupported
            FROM articles a CROSS JOIN jobs q LEFT JOIN (
                SELECT update_time,pending_count FROM sys_article_job WHERE kind='incremental'
                ORDER BY update_time DESC,id DESC LIMIT 1
            ) j ON true
            """, ct, ArticleInputs.Parameters())).Single();

        // 先分别聚合资源和成功详情。资源重试仅是尝试，覆盖原文只刷新成功时间。
        var channels = await db.QueryToListAsync(r => new ChannelHealth(r.GetInt64(0), r.GetString(1),
            r.IsDBNull(2) ? null : GetDateTime(r, 2), GetNullableInt32(r, 3), r.GetInt64(4), r.GetInt64(5),
            r.GetInt64(6), IsStale(GetNullableString(r, 7), summary.Now, GetDateTime(r, 8), staleHours), r.GetBoolean(9),
            r.IsDBNull(10) ? null : GetDateTime(r, 10), r.IsDBNull(11) ? null : GetDateTime(r, 11),
            r.IsDBNull(12) ? null : GetDateTime(r, 12), r.IsDBNull(13) ? null : r.GetInt64(13),
            r.IsDBNull(14) ? null : r.GetInt64(14), r.IsDBNull(15) ? null : GetDateTime(r, 15)), """
            WITH recent AS (
                SELECT id,task_detail->>'channel_id' AS channel_id,status,create_time,update_time,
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
            ), freshness AS (
                SELECT channel_id,max(update_time) AS updated,min(create_time) AS first FROM data_source GROUP BY channel_id
            ), success AS (
                SELECT channel_id,max(update_time) AS written,max(create_time) AS added
                FROM data_detail WHERE exec_status='success' GROUP BY channel_id
            ), expiry AS (
                SELECT s.channel_id,count(DISTINCT s.id) AS sources,count(d.id) AS details,count(a.id) AS articles
                FROM data_source s JOIN channel c ON c.id=s.channel_id
                LEFT JOIN data_detail d ON d.source_id=s.id LEFT JOIN processed_article a ON a.detail_id=d.id
                WHERE @preview AND c.retention_days IS NOT NULL
                  AND (extract(epoch from now()-s.create_time) > c.retention_days::bigint*86400)
                GROUP BY s.channel_id
            )
            SELECT c.id,c.channel_name,f.updated,c.retention_days,
                coalesce(e.sources,0),coalesce(e.details,0),coalesce(e.articles,0),
                CASE WHEN c.status='active' THEN c.schedule::text END,
                coalesce(s.written,least(c.create_time,f.first)),c.status='active' AND coalesce(r.repeated,false),
                greatest(f.updated,r.attempted,l.last_run_at),s.written,s.added,r.inactive,r.abandoned,r.last_success
            FROM channel c LEFT JOIN freshness f ON f.channel_id=c.id LEFT JOIN expiry e ON e.channel_id=c.id
            LEFT JOIN success s ON s.channel_id=c.id LEFT JOIN rounds r ON r.channel_id=c.id::text
            LEFT JOIN sys_channel_schedule l ON l.channel_id=c.id ORDER BY c.id
            """, ct, Parameter("threshold", failureThreshold), Parameter("inactive", inactivitySeconds),
            Parameter("preview", preview));
        return summary with { Channels = channels };
    }, ct);

    /// <summary>禁止在表或关键列缺失、冲突键不可用于 upsert 时启动，检查本身不改动结构。</summary>
    internal Task CheckSchemaAsync(CancellationToken ct) => ExecuteAsync(async db =>
    {
        var missing = await db.QueryToListAsync(r => r.GetString(0), """
            WITH required(name,keys) AS (VALUES
                ('channel_category','path'),('channel','id'),('crawler_adapter','code'),
                ('data_source','channel_id,record_key'),('data_detail','source_id,record_key'),
                ('processed_article','detail_id'),('sys_node','node_id'),('sys_task','id'),
                ('sys_channel_schedule','channel_id'),('sys_article_job','id'))
            SELECT name FROM required r WHERE NOT EXISTS (
                SELECT 1 FROM pg_index i WHERE i.indrelid=to_regclass(r.name)
                  AND i.indisunique AND i.indisvalid AND i.indimmediate AND i.indpred IS NULL AND i.indexprs IS NULL
                  AND (SELECT string_agg(a.attname,',' ORDER BY k.ord)
                       FROM unnest(i.indkey) WITH ORDINALITY k(num,ord)
                       JOIN pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=k.num
                       WHERE k.ord<=i.indnkeyatts)=r.keys)
            UNION ALL
            SELECT t.name||'.'||col FROM (VALUES
                ('sys_article_job','id kind status from_id to_id last_id succeeded failed pending_count skipped storage_failures storage_detail_id storage_input_time next_attempt_at last_error create_time update_time'),
                ('sys_channel_schedule','channel_id last_run_at'),
                ('sys_task','id node_id task_type task_detail status extra create_time update_time'),
                ('channel','id category_id channel_name source_adapter detail_adapter write_mode retention_days schedule status extra create_time update_time'),
                ('data_source','id channel_id record_key adapter detail_adapter raw write_mode exec_status extra create_time update_time'),
                ('data_detail','id channel_id source_id record_key fetch_url adapter raw write_mode exec_status extra create_time update_time'),
                ('processed_article','id detail_id input_update_time parser_code parser_version source_url title body status fail_count next_retry_at last_error update_time')
            ) t(name,columns) CROSS JOIN LATERAL unnest(string_to_array(t.columns,' ')) AS col
            WHERE NOT EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid=to_regclass(t.name)
                AND a.attname=col AND a.attnum>0 AND NOT a.attisdropped)
            """, ct);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"数据库缺少必要表、列或唯一约束，请先执行基线：{string.Join('、', missing)}");
        }
        return 0;
    }, ct);
}
