-- ============================================================
-- k-spider 系统设施表物理结构基线
-- 语义、状态机与调度机制唯一权威见 docs/10-architecture/distributed.md
-- 本文件只定义物理结构 / 约束 / 索引 / 注释，不重复规则
-- 幂等脚本，可在停写后重复执行
-- ============================================================

-- ============================================================
-- sys_node 节点注册表（admin 内存花名册的镜像）
-- ============================================================
CREATE TABLE IF NOT EXISTS sys_node (
    id           bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    node_id      uuid NOT NULL UNIQUE,
                                           -- 节点唯一标识：启动时生成，不持久化（节点即牲口，
                                           --   重启即新身份）；名下任务靠 sys_task 对账重派收敛
    node_type    text NOT NULL
        CHECK (node_type IN ('admin', 'crawler', 'process')),
                                           -- 服务类型：admin 调度器 / crawler 抓取节点 /
                                           --   process 加工节点（预留，同一套机制接入）
    status       text NOT NULL DEFAULT 'online'
        CHECK (status IN ('online', 'offline')),
                                           -- online 运行中 / offline 已下线（删除前墓碑态，
                                           --   admin 随后清删行）；在线判定在 admin 内存
                                           --   （网络心跳），本表只是镜像
    ip           text,
                                           -- 节点地址：仅展示/诊断（可由连接远端地址或节点
                                           --   自报填充），不作调度依据
    port         int,
                                           -- 节点端口：仅展示/诊断；gRPC 由节点主动连 admin，
                                           --   节点不监听入站端口
    device       jsonb,
                                           -- 硬件信息（ipv4/ipv6/host/mac/cpu 核数/内存/磁盘/
                                           --   带宽等），节点自报、尽力提供、可空；仅展示与
                                           --   容量评估，不作调度依据
    extra        jsonb NOT NULL DEFAULT '{}',
        -- 节点扩展信息（注册时自报）；语义见 docs/10-architecture/distributed.md
    create_time  timestamptz NOT NULL DEFAULT now(),
    update_time  timestamptz NOT NULL DEFAULT now()
);
COMMENT ON TABLE sys_node IS '节点注册表：admin 内存花名册的镜像（在线判定在 admin 网络心跳，不入库）';
COMMENT ON COLUMN sys_node.id IS '代理主键';
COMMENT ON COLUMN sys_node.node_id IS '节点唯一标识：启动时生成、不持久化（重启即新身份），唯一';
COMMENT ON COLUMN sys_node.node_type IS '服务类型：admin 调度器 / crawler 抓取节点 / process 加工节点（预留）';
COMMENT ON COLUMN sys_node.status IS '节点状态：online 运行中 / offline 已下线（删除前墓碑态，admin 清删）';
COMMENT ON COLUMN sys_node.ip IS '节点地址：仅展示/诊断，不作调度依据';
COMMENT ON COLUMN sys_node.port IS '节点端口：仅展示/诊断；gRPC 无节点入站端口';
COMMENT ON COLUMN sys_node.device IS '硬件信息（ipv4/ipv6/host/mac/cpu/内存/磁盘/带宽等）：节点自报、尽力提供、可空，不作调度依据';
COMMENT ON COLUMN sys_node.extra IS '节点扩展信息（注册时自报）；语义见 docs/10-architecture/distributed.md';
COMMENT ON COLUMN sys_node.create_time IS '创建时间（首次注册）';
COMMENT ON COLUMN sys_node.update_time IS '修改时间（注册与状态变更时更新；心跳只进 admin 内存）';

-- ============================================================
-- sys_task 任务表（admin 中央调度的任务包，一渠道一轮一行）
-- ============================================================
CREATE TABLE IF NOT EXISTS sys_task (
    id           bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    node_id      uuid NOT NULL,
                                           -- 执行节点（sys_node.node_id 引用）；
                                           --   不建外键：节点行会被清删而任务行还在
    task_type    text NOT NULL,
                                           -- 任务类型（渠道列表轮 / 详情回填轮 / 平台任务等，
                                           --   取值随 crawler 实现注册，开放集合由代码校验）
    task_detail  jsonb NOT NULL,
                                           -- 任务包内容（channel_id/轮次类型/批量上限/时间窗/
                                           --   运行上限快照等）；粒度与语义见 docs/10-architecture/distributed.md
    status       text NOT NULL DEFAULT 'pushing'
        CHECK (status IN ('pushing', 'push_failed', 'pushed', 'running',
                          'run_failed', 'success', 'abandoned', 'cancelled')),
                                           -- 任务状态（取值见 CHECK；状态机见 docs/10-architecture/distributed.md）
    extra        jsonb NOT NULL DEFAULT '{}',
        -- 状态时间戳、进度、fail_count、派发 token；语义见 docs/10-architecture/distributed.md
    create_time  timestamptz NOT NULL DEFAULT now(),
    update_time  timestamptz NOT NULL DEFAULT now()
                                           -- 随状态与进度回报更新；对账判据见 docs/10-architecture/distributed.md
);
COMMENT ON TABLE sys_task IS '任务表：admin 中央调度的任务包（一渠道一轮一行），节点直写运行状态';
COMMENT ON COLUMN sys_task.id IS '代理主键';
COMMENT ON COLUMN sys_task.node_id IS '执行节点（sys_node.node_id 引用，不建外键：节点行会被清删）';
COMMENT ON COLUMN sys_task.task_type IS '任务类型：渠道列表轮/详情回填轮/平台任务等（开放集合，代码注册表校验）';
COMMENT ON COLUMN sys_task.task_detail IS '任务包内容（channel_id/轮次类型/批量上限/时间窗/运行上限快照等）；语义见 docs/10-architecture/distributed.md';
COMMENT ON COLUMN sys_task.status IS '任务状态（取值见 CHECK；状态机见 docs/10-architecture/distributed.md）';
COMMENT ON COLUMN sys_task.extra IS '状态时间戳、进度、fail_count、派发 token；语义见 docs/10-architecture/distributed.md';
COMMENT ON COLUMN sys_task.create_time IS '创建时间（任务发布）';
COMMENT ON COLUMN sys_task.update_time IS '修改时间：随状态与进度回报更新；对账判据见 docs/10-architecture/distributed.md';

-- 对账扫描索引路径（判据语义见 docs/10-architecture/distributed.md）
CREATE INDEX IF NOT EXISTS sys_task_reconcile_idx ON sys_task (status, update_time);

-- 节点维度：节点判死后重派其名下非终态任务
CREATE INDEX IF NOT EXISTS sys_task_node_idx ON sys_task (node_id, status);

-- 调度进度与短期任务历史分离，重跑基线只推进，不降低进度。
CREATE TABLE IF NOT EXISTS sys_channel_schedule (
    channel_id bigint PRIMARY KEY REFERENCES channel(id) ON DELETE CASCADE,
    last_run_at timestamptz NOT NULL
);
COMMENT ON TABLE sys_channel_schedule IS '每渠道最近建单时间，独立于任务历史保留期';
COMMENT ON COLUMN sys_channel_schedule.channel_id IS '渠道主键，随渠道删除';
COMMENT ON COLUMN sys_channel_schedule.last_run_at IS '最近一次成功建单的数据库时间';

INSERT INTO sys_channel_schedule(channel_id,last_run_at)
SELECT c.id,max(t.create_time) FROM sys_task t
JOIN channel c ON c.id::text = ltrim(t.task_detail->>'channel_id','0')
GROUP BY c.id
ON CONFLICT(channel_id) DO UPDATE SET last_run_at=excluded.last_run_at
WHERE sys_channel_schedule.last_run_at < excluded.last_run_at;

-- 周期加工的运行记录兼作可断点续做的重放队列。
CREATE TABLE IF NOT EXISTS sys_article_job (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    kind text NOT NULL CHECK(kind IN ('incremental','replay')),
    status text NOT NULL,
    from_id bigint,
    to_id bigint,
    last_id bigint NOT NULL DEFAULT 0,
    succeeded bigint NOT NULL DEFAULT 0 CHECK(succeeded >= 0),
    failed bigint NOT NULL DEFAULT 0 CHECK(failed >= 0),
    create_time timestamptz NOT NULL DEFAULT now(),
    update_time timestamptz NOT NULL DEFAULT now(),
    CHECK ((kind='replay' AND from_id IS NOT NULL AND to_id IS NOT NULL AND from_id>0 AND to_id>=from_id)
        OR (kind='incremental' AND status='completed' AND from_id IS NULL AND to_id IS NULL))
);
-- 同一迁移兼容旧表和新表。历史完成记录未统计跳过数，不能伪造为零。
ALTER TABLE sys_article_job
    ADD COLUMN IF NOT EXISTS pending_count bigint,
    ADD COLUMN IF NOT EXISTS skipped bigint CHECK(skipped >= 0),
    ADD COLUMN IF NOT EXISTS storage_failures int NOT NULL DEFAULT 0 CHECK(storage_failures >= 0),
    ADD COLUMN IF NOT EXISTS storage_detail_id bigint,
    ADD COLUMN IF NOT EXISTS storage_input_time timestamptz,
    ADD COLUMN IF NOT EXISTS next_attempt_at timestamptz,
    ADD COLUMN IF NOT EXISTS last_error text,
    DROP CONSTRAINT IF EXISTS sys_article_job_status_check,
    ADD CONSTRAINT sys_article_job_status_check CHECK(status IN ('queued','completed','paused'));
ALTER TABLE sys_article_job ALTER COLUMN skipped SET DEFAULT 0;
-- 不把旧作业的失败或人工恢复时间冒充游标推进时间。
ALTER TABLE sys_article_job ADD COLUMN IF NOT EXISTS last_progress_at timestamptz;
COMMENT ON COLUMN sys_article_job.last_progress_at IS '重放末条编号最近推进时刻，尚无或旧作业未知时为空';
ALTER TABLE sys_article_job ADD COLUMN IF NOT EXISTS resumed_at timestamptz;
COMMENT ON COLUMN sys_article_job.resumed_at IS '最近一次人工恢复，重新计算可执行等待时间，旧作业不推算';
ALTER TABLE sys_article_job ADD COLUMN IF NOT EXISTS retry_first boolean NOT NULL DEFAULT false;
COMMENT ON COLUMN sys_article_job.retry_first IS '周期加工本批优先重试，用于奇数名额的轮转';

-- 原有心跳没有分项，不能以默认零冒充已巡检。
ALTER TABLE sys_article_job
    ADD COLUMN IF NOT EXISTS next_lane int CHECK(next_lane BETWEEN 0 AND 2),
    ADD COLUMN IF NOT EXISTS fresh_pending bigint CHECK(fresh_pending >= 0),
    ADD COLUMN IF NOT EXISTS upgrade_pending bigint CHECK(upgrade_pending >= 0),
    ADD COLUMN IF NOT EXISTS retry_pending bigint CHECK(retry_pending >= 0),
    ADD COLUMN IF NOT EXISTS oldest_ready_at timestamptz,
    ADD COLUMN IF NOT EXISTS upgrade_since timestamptz,
    ADD COLUMN IF NOT EXISTS last_success_at timestamptz;
COMMENT ON COLUMN sys_article_job.next_lane IS '下一轮从首次或变更、重试、换版三类中的哪一类开始';
COMMENT ON COLUMN sys_article_job.fresh_pending IS '可执行的首次加工或原文变更数';
COMMENT ON COLUMN sys_article_job.upgrade_pending IS '可执行的解析器换版数';
COMMENT ON COLUMN sys_article_job.retry_pending IS '已到期内容重试数';
COMMENT ON COLUMN sys_article_job.oldest_ready_at IS '最早可执行待办时间';
COMMENT ON COLUMN sys_article_job.upgrade_since IS '连续发现可执行换版待办的起点';
COMMENT ON COLUMN sys_article_job.last_success_at IS '最近有增量成功产出的周期时间';

COMMENT ON TABLE sys_article_job IS '周期增量和管理端重放的批次结果与进度';
COMMENT ON COLUMN sys_article_job.id IS '作业编号';
COMMENT ON COLUMN sys_article_job.kind IS '增量或区间重放';
COMMENT ON COLUMN sys_article_job.status IS '排队、暂停或已处理完，解析失败另计';
COMMENT ON COLUMN sys_article_job.from_id IS '重放详情下界，含';
COMMENT ON COLUMN sys_article_job.to_id IS '重放详情上界，含';
COMMENT ON COLUMN sys_article_job.last_id IS '最近提交的详情编号，零表示尚无';
COMMENT ON COLUMN sys_article_job.succeeded IS '成功文章数';
COMMENT ON COLUMN sys_article_job.failed IS '解析失败文章数';
COMMENT ON COLUMN sys_article_job.skipped IS '已扫描但不可加工的原文数，旧历史可能未知';
COMMENT ON COLUMN sys_article_job.storage_failures IS '本批连续存储故障次数，独立于文章解析失败';
COMMENT ON COLUMN sys_article_job.storage_detail_id IS '写入失败的详情编号，不关联或删除原文';
COMMENT ON COLUMN sys_article_job.storage_input_time IS '只隔离本次写入失败的原文版本';
COMMENT ON COLUMN sys_article_job.next_attempt_at IS '退避截止时间，空表示无等待';
COMMENT ON COLUMN sys_article_job.last_error IS '最近存储故障的脱敏摘要';
COMMENT ON COLUMN sys_article_job.pending_count IS '增量批次提交前可立即加工的剩余数';
COMMENT ON COLUMN sys_article_job.create_time IS '入队时间';
COMMENT ON COLUMN sys_article_job.update_time IS '最近批次提交时刻';
-- 旧作业和未声明提交意图的请求均为空，独立重复重放同一范围仍然合法。
ALTER TABLE sys_article_job ADD COLUMN IF NOT EXISTS request_id uuid;
COMMENT ON COLUMN sys_article_job.request_id IS '控制台重放请求编号，作业保留期间唯一';
CREATE UNIQUE INDEX IF NOT EXISTS sys_article_job_request_idx ON sys_article_job(request_id);
CREATE INDEX IF NOT EXISTS sys_article_job_status_idx ON sys_article_job(status,id);
CREATE INDEX IF NOT EXISTS sys_article_job_blocked_idx ON sys_article_job(storage_detail_id,storage_input_time)
    WHERE storage_failures>0 AND status IN ('queued','paused');

-- 一条详情最多一个当前故障。输入或解析器变化时换用新的操作编号，避免旧界面恢复错误版本。
CREATE TABLE IF NOT EXISTS sys_article_fault (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    detail_id bigint NOT NULL UNIQUE REFERENCES data_detail(id) ON DELETE CASCADE,
    input_time timestamptz NOT NULL,
    parser_code text NOT NULL,
    parser_version int NOT NULL CHECK (parser_version > 0),
    attempts int NOT NULL CHECK (attempts BETWEEN 1 AND 5),
    last_error text NOT NULL,
    next_attempt_at timestamptz,
    create_time timestamptz NOT NULL DEFAULT now(),
    update_time timestamptz NOT NULL DEFAULT now(),
    CHECK ((attempts=5) = (next_attempt_at IS NULL))
);
COMMENT ON TABLE sys_article_fault IS '增量加工写入隔离，按详情版本识别';
COMMENT ON COLUMN sys_article_fault.id IS '当前隔离编号';
COMMENT ON COLUMN sys_article_fault.detail_id IS '详情编号';
COMMENT ON COLUMN sys_article_fault.input_time IS '拒写输入的更新时间';
COMMENT ON COLUMN sys_article_fault.parser_code IS '拒写解析器';
COMMENT ON COLUMN sys_article_fault.parser_version IS '拒写解析器版本';
COMMENT ON COLUMN sys_article_fault.attempts IS '同版本连续拒写次数';
COMMENT ON COLUMN sys_article_fault.last_error IS '脱敏存储错误';
COMMENT ON COLUMN sys_article_fault.next_attempt_at IS '下次可执行时间，空表示暂停';
COMMENT ON COLUMN sys_article_fault.create_time IS '首次拒写时间';
COMMENT ON COLUMN sys_article_fault.update_time IS '最近拒写时间';

-- 调整队列时间不改变输入版本。暂停故障只允许按当前编号恢复。
CREATE TABLE IF NOT EXISTS sys_detail_fault (
    id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    source_id bigint NOT NULL UNIQUE REFERENCES data_source(id) ON DELETE CASCADE,
    input_hash bytea NOT NULL,
    attempts int NOT NULL CHECK (attempts BETWEEN 1 AND 5),
    last_error text NOT NULL,
    next_attempt_at timestamptz,
    update_time timestamptz NOT NULL DEFAULT now(),
    CHECK ((attempts=5) = (next_attempt_at IS NULL))
);
COMMENT ON TABLE sys_detail_fault IS '按资源输入版本隔离单条详情拒写';
COMMENT ON COLUMN sys_detail_fault.id IS '本次隔离的恢复编号';
COMMENT ON COLUMN sys_detail_fault.source_id IS '待回填的资源编号';
COMMENT ON COLUMN sys_detail_fault.input_hash IS '排除运行进度的资源输入摘要';
COMMENT ON COLUMN sys_detail_fault.attempts IS '本版本连续拒写次数';
COMMENT ON COLUMN sys_detail_fault.last_error IS '脱敏存储错误';
COMMENT ON COLUMN sys_detail_fault.next_attempt_at IS '下次可领取时间，空表示暂停';
COMMENT ON COLUMN sys_detail_fault.update_time IS '最近拒写时间';

CREATE TABLE IF NOT EXISTS sys_host_cooldown (
    host text PRIMARY KEY,
    lease_token uuid,
    lease_until timestamptz,
    cooldown_until timestamptz,
    last_error text,
    CHECK ((lease_token IS NULL) = (lease_until IS NULL)),
    CHECK ((cooldown_until IS NULL) = (last_error IS NULL))
);
-- 恢复标识不携带采集令牌。旧库保留所有等待期限和在途许可，升级时只补齐编号。
ALTER TABLE sys_host_cooldown
    ADD COLUMN IF NOT EXISTS review_id uuid NOT NULL DEFAULT gen_random_uuid(),
    ADD COLUMN IF NOT EXISTS released_token uuid;
CREATE UNIQUE INDEX IF NOT EXISTS sys_host_review_idx ON sys_host_cooldown(review_id);
COMMENT ON COLUMN sys_host_cooldown.review_id IS '每次领取刷新，只允许核对对应的过期许可';
COMMENT ON COLUMN sys_host_cooldown.released_token IS '最近一次已确认释放的令牌，仅用于内部幂等补记';

COMMENT ON TABLE sys_host_cooldown IS '同库采集节点共享的主机请求许可与冷却';
COMMENT ON COLUMN sys_host_cooldown.host IS '规范化的小写主机名';
COMMENT ON COLUMN sys_host_cooldown.lease_token IS '仅允许当前请求释放许可';
COMMENT ON COLUMN sys_host_cooldown.lease_until IS '释放未确认时最早允许人工核对的数据库时间';
COMMENT ON COLUMN sys_host_cooldown.cooldown_until IS '主机允许再次请求的最早时间';
COMMENT ON COLUMN sys_host_cooldown.last_error IS '触发冷却的脱敏原因';

-- 只保留巡检汇总，时段主键同时限制重复写与历史读取范围。
CREATE TABLE IF NOT EXISTS sys_monitor_sample (
    bucket           timestamptz PRIMARY KEY,
    sampled_at       timestamptz NOT NULL,
    alerts           int NOT NULL,
    online_nodes     int NOT NULL,
    running_tasks    bigint NOT NULL,
    pending          bigint,
    failed_articles  bigint NOT NULL,
    queued_jobs      bigint NOT NULL
);
COMMENT ON TABLE sys_monitor_sample IS '最近七天成功巡检的五分钟汇总';
COMMENT ON COLUMN sys_monitor_sample.bucket IS '按数据库时钟对齐的 UTC 五分钟起点';
COMMENT ON COLUMN sys_monitor_sample.sampled_at IS '该时段首次成功入库的巡检时间';
COMMENT ON COLUMN sys_monitor_sample.alerts IS '当前触发的告警条数';
COMMENT ON COLUMN sys_monitor_sample.online_nodes IS '在线采集连接数';
COMMENT ON COLUMN sys_monitor_sample.running_tasks IS '在线采集节点自报在跑合计';
COMMENT ON COLUMN sys_monitor_sample.pending IS '最近加工待办数，心跳缺失时为空';
COMMENT ON COLUMN sys_monitor_sample.failed_articles IS '当前输入解析失败的文章数';
COMMENT ON COLUMN sys_monitor_sample.queued_jobs IS '含退避等待的排队重放数';
