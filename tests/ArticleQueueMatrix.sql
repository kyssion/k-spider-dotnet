-- 仅用于测试独占的空 schema。只检查候选状态，不调用正文解析器，空字节不充当来源响应。
-- 同花顺两种格式故意共用主机。编号与预期结果由两端测试独立核对，不引用生产映射。
INSERT INTO channel_category(name,path) VALUES ('差分','matrix');
INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'输入对照','s','d');
INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw) VALUES (1,'matrix','s','d','');

INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,exec_status,update_time)
SELECT 1,1,n::text,'https://' || CASE n
    WHEN 10 THEN 'unregistered.example'
    WHEN 23 THEN 'api-one-wscn.awtmt.com'
    WHEN 24 THEN 'newsinfo.eastmoney.com'
    ELSE 'news.10jqka.com.cn' END || '/' || n,
    CASE WHEN n IN (2,4,7,15,16) THEN 'ths.flash.detail'
         WHEN n=9 THEN 'glh.live.detail'
         WHEN n=23 THEN 'wscn.article.detail'
         WHEN n=24 THEN 'eastmoney.news.detail'
         ELSE 'web.html.detail' END,
    '',CASE WHEN n=11 THEN 'failed' ELSE 'success' END,now()-interval '2 hours'
-- 以整数生成顺序分配主键，不能按投影中的文本键对 1、10、2 排序。
FROM generate_series(1,24) AS cases(n) ORDER BY cases.n;

-- 3、4 对调格式但地址和时间不变。5 的旧版失败尚未到期。12、13 分别只改变时间和地址。
INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,
    status,title,body,fail_count,next_retry_at,last_error)
SELECT d.id,d.update_time-CASE WHEN d.id=12 THEN interval '1 second' ELSE interval '0' END,
    a.code,a.version,CASE WHEN d.id=13 THEN '旧地址' ELSE d.fetch_url END,
    CASE WHEN a.retry IS NULL THEN 'success' ELSE 'failed' END,
    CASE WHEN a.retry IS NULL THEN '标题' END,CASE WHEN a.retry IS NULL THEN '正文' END,
    CASE WHEN a.retry IS NULL THEN 0 ELSE 2 END,now()+a.retry*interval '1 hour',
    CASE WHEN a.retry IS NOT NULL THEN '内容失败' END
FROM data_detail d JOIN (VALUES
    (3,'ths.flash',1,NULL),(4,'ths.today',2,NULL),(5,'ths.today',1,1),
    (6,'ths.today',2,-1),(7,'ths.flash',1,1),(8,'ths.today',2,NULL),
    (12,'ths.today',2,NULL),(13,'ths.today',2,NULL),(16,'ths.flash',1,-1),
    (21,'ths.today',2,NULL),(22,'ths.today',2,-1),(23,'wscn.article',1,NULL)
) a(id,code,version,retry) ON d.id=a.id;

-- 14、22 已暂停，15 退避中，16 已到期，17 属于旧版本，21 已有同版成功结果。
INSERT INTO sys_article_fault(detail_id,input_time,parser_code,parser_version,attempts,last_error,next_attempt_at)
SELECT id,update_time,CASE WHEN id IN (15,16) THEN 'ths.flash' ELSE 'ths.today' END,
    CASE WHEN id IN (15,16,17) THEN 1 ELSE 2 END,CASE WHEN id IN (15,16) THEN 1 ELSE 5 END,
    '拒写',CASE WHEN id=15 THEN now()+interval '1 hour' WHEN id=16 THEN now()-interval '1 hour' END
FROM data_detail WHERE id IN (14,15,16,17,21,22);

-- 18、19 为当前重放阻塞，20 已经换过原文。
INSERT INTO sys_article_job(kind,status,from_id,to_id,storage_failures,storage_detail_id,storage_input_time,next_attempt_at)
SELECT 'replay',CASE WHEN id=19 THEN 'queued' ELSE 'paused' END,id,id,1,id,
    CASE WHEN id=20 THEN update_time-interval '1 second' ELSE update_time END,
    CASE WHEN id=19 THEN now()+interval '1 hour' END
FROM data_detail WHERE id IN (18,19,20);
