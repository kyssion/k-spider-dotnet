using KSpider.Admin.Repository.Models;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>用数据库时钟核对业务产出，避免宿主机时钟偏差触发错误告警。</summary>
internal sealed class PostgresOperationsRepository(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    internal sealed record Metrics(DateTime Now, DateTime? LastCycleAt, long? Pending, long Failed, long Queued,
        IReadOnlyList<ChannelHealth> Channels);

    internal Task<Metrics> ReadAsync(int failureThreshold, int staleHours, bool preview, CancellationToken ct) => ExecuteAsync(async db =>
    {
        var summary = (await db.QueryToListAsync(r => new Metrics(GetDateTime(r, 0),
            r.IsDBNull(1) ? null : GetDateTime(r, 1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), []),
            """
            SELECT now(),j.update_time,j.pending_count,
                (SELECT count(*) FROM processed_article WHERE status='failed'),
                (SELECT count(*) FROM sys_article_job WHERE status='queued')
            FROM (SELECT 1) AS seed LEFT JOIN (
                SELECT update_time,pending_count FROM sys_article_job WHERE kind='incremental'
                ORDER BY update_time DESC,id DESC LIMIT 1
            ) j ON true
            """, ct)).Single();

        // 预览按资源去重，避免一份资源对应多条详情时重复计数。定时巡检不做级联影响扫描。
        var channels = await db.QueryToListAsync(r => new ChannelHealth(r.GetInt64(0), r.GetString(1),
            r.IsDBNull(2) ? null : GetDateTime(r, 2), GetNullableInt32(r, 3), r.GetInt64(4), r.GetInt64(5),
            r.GetInt64(6), r.GetBoolean(7), r.GetBoolean(8)), """
            WITH recent AS (
                SELECT task_detail->>'channel_id' AS channel_id,status,
                    row_number() OVER(PARTITION BY task_detail->>'channel_id' ORDER BY create_time DESC,id DESC) AS rn
                FROM sys_task WHERE status IN ('success','run_failed','push_failed','abandoned')
            ), failures AS (
                SELECT channel_id FROM recent WHERE rn<=@threshold GROUP BY channel_id
                HAVING count(*)=@threshold AND bool_and(status<>'success')
            ), freshness AS (
                SELECT channel_id,max(update_time) AS updated FROM data_source GROUP BY channel_id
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
                c.status='active' AND coalesce(c.schedule->>'enabled','false')='true'
                  AND greatest(c.update_time,f.updated)<now()-make_interval(hours=>@hours),
                c.status='active' AND failures.channel_id IS NOT NULL
            FROM channel c LEFT JOIN freshness f ON f.channel_id=c.id LEFT JOIN expiry e ON e.channel_id=c.id
            LEFT JOIN failures ON failures.channel_id=c.id::text ORDER BY c.id
            """, ct, Parameter("threshold", failureThreshold), Parameter("hours", staleHours),
            Parameter("preview", preview));
        return summary with { Channels = channels };
    }, ct);

    /// <summary>禁止在表缺失或冲突键不可用于 upsert 时启动，检查本身不改动结构。</summary>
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
            """, ct);
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"数据库缺少必要表或唯一约束，请先执行基线：{string.Join('、', missing)}");
        }
        return 0;
    }, ct);
}
