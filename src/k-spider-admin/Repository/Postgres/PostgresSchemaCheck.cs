using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>启动自检发现结构缺失，仅携带预先登记的对象名，供宿主报告部署错误。</summary>
internal sealed class SchemaMismatchException(string names)
    : InvalidOperationException($"数据库必要表、列类型或唯一约束不匹配，请先执行基线：{names}");

/// <summary>在监听端口前单独核对管理端依赖的表、列与唯一键，不依赖运行保障查询或后台巡检。</summary>
internal sealed class PostgresSchemaCheck(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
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
