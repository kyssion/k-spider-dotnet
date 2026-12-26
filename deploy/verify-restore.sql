-- 在静止的来源库和恢复库分别执行，按相同顺序输出可比对的汇总，不打印原文或凭据。
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL TIME ZONE 'UTC';
SET LOCAL DateStyle = 'ISO, YMD';
SET LOCAL bytea_output = 'hex';
SELECT 'adapter', count(*) FROM crawler_adapter;
SELECT 'category', count(*) FROM channel_category;
SELECT 'channel', status, count(*) FROM channel GROUP BY status ORDER BY status;
SELECT 'source', channel_id, count(*), sum(octet_length(raw)) FROM data_source GROUP BY channel_id ORDER BY channel_id;
SELECT 'detail', channel_id, count(*), sum(octet_length(raw)) FROM data_detail GROUP BY channel_id ORDER BY channel_id;
SELECT 'article', status, count(*), sum(octet_length(body)) FROM processed_article GROUP BY status ORDER BY status;
SELECT 'monitor',bucket,sampled_at,alerts,online_nodes,running_tasks,pending,failed_articles,queued_jobs
FROM sys_monitor_sample ORDER BY bucket;
SELECT 'schedule', channel_id, last_run_at FROM sys_channel_schedule ORDER BY channel_id;
SELECT 'job', id, kind, status, from_id, to_id, last_id, succeeded, failed, pending_count,
    next_lane, fresh_pending, upgrade_pending, retry_pending, oldest_ready_at, upgrade_since, last_success_at,
    last_progress_at, resumed_at, skipped, storage_failures, storage_detail_id, storage_input_time, next_attempt_at, last_error, create_time, update_time
FROM sys_article_job ORDER BY id;
SELECT 'node', status, count(*) FROM sys_node GROUP BY status ORDER BY status;
SELECT 'task', status, count(*) FROM sys_task GROUP BY status ORDER BY status;

-- 按主键流式输出每行完整摘要，避免只比对条数和长度，也不把原始数据写入日志。
SELECT 'crawler_adapter',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM crawler_adapter t ORDER BY 2;
SELECT 'channel_category',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM channel_category t ORDER BY 2;
SELECT 'channel',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM channel t ORDER BY 2;
SELECT 'data_source',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM data_source t ORDER BY 2;
SELECT 'data_detail',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM data_detail t ORDER BY 2;
SELECT 'processed_article',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM processed_article t ORDER BY 2;
SELECT 'sys_channel_schedule',channel_id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM sys_channel_schedule t ORDER BY 2;
SELECT 'sys_article_job',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM sys_article_job t ORDER BY 2;
SELECT 'sys_article_fault',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM sys_article_fault t ORDER BY 2;
SELECT 'sys_node',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM sys_node t ORDER BY 2;
SELECT 'sys_detail_fault',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM sys_detail_fault t ORDER BY 2;
SELECT 'sys_host_cooldown',host,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM sys_host_cooldown t ORDER BY 2;
SELECT 'sys_task',id,encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') FROM sys_task t ORDER BY 2;

-- 恢复后的首次写入依赖序列进度。仅检查上述表所属的身份序列。
SELECT s.relname,pg_sequence_last_value(s.oid)
FROM pg_class s JOIN pg_depend d ON d.objid=s.oid AND d.classid='pg_class'::regclass
JOIN pg_class t ON t.oid=d.refobjid AND d.refclassid='pg_class'::regclass
WHERE s.relkind='S' AND t.relnamespace=current_schema()::regnamespace AND d.deptype IN ('i','a')
  AND t.relname IN ('crawler_adapter','channel_category','channel','data_source','data_detail','processed_article',
                    'sys_article_job','sys_article_fault','sys_detail_fault','sys_node','sys_task')
ORDER BY s.relname COLLATE "C";

-- 检查跨表归属，两个库有同样的异常也不能算恢复成功。
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM data_detail d LEFT JOIN data_source s ON s.id = d.source_id
               WHERE s.channel_id IS DISTINCT FROM d.channel_id)
       OR EXISTS (SELECT 1 FROM processed_article a LEFT JOIN data_detail d ON d.id = a.detail_id
                  WHERE d.id IS NULL) THEN
        RAISE EXCEPTION '详情或文章归属异常';
    END IF;
END $$;
COMMIT;
