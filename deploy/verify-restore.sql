-- 在静止的来源库和恢复库分别执行，按相同顺序输出可比对的汇总，不打印原文或凭据。
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;
SELECT 'adapter', count(*) FROM crawler_adapter;
SELECT 'category', count(*) FROM channel_category;
SELECT 'channel', status, count(*) FROM channel GROUP BY status ORDER BY status;
SELECT 'source', channel_id, count(*), sum(octet_length(raw)) FROM data_source GROUP BY channel_id ORDER BY channel_id;
SELECT 'detail', channel_id, count(*), sum(octet_length(raw)) FROM data_detail GROUP BY channel_id ORDER BY channel_id;
SELECT 'article', status, count(*), sum(octet_length(body)) FROM processed_article GROUP BY status ORDER BY status;
SELECT 'schedule', channel_id, last_run_at FROM sys_channel_schedule ORDER BY channel_id;
SELECT 'job', id, kind, status, from_id, to_id, last_id, succeeded, failed, pending_count,
    skipped, storage_failures, storage_detail_id, storage_input_time, next_attempt_at, last_error, create_time, update_time
FROM sys_article_job ORDER BY id;
SELECT 'node', status, count(*) FROM sys_node GROUP BY status ORDER BY status;
SELECT 'task', status, count(*) FROM sys_task GROUP BY status ORDER BY status;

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
