# k-spider 分布式架构方案

> 状态：持续更新
> 最后更新：2026-12-31

本文定义系统设施表语义、状态机、调度、对账、取消与故障边界；物理结构以
[002_sys_tables.sql](../../db/002_sys_tables.sql) 为唯一权威。业务表、平台架构与认证见本文「相关文档」。

## 定位与职责

admin 是中央调度器与集群维护工具，crawler 是执行节点。admin 读 `channel.schedule` 规划渠道轮任务包并按执行能力和负载派发；crawler 只执行收到的任务包，不自行发现渠道、不自行定时。任务状态持久化在 `sys_task`。admin 重启后靠节点重连与对账恢复。

设计取舍：admin 单机 + 自动重启优先于主从；节点不保留本地持久状态，可以替换；不做优雅下线（draining），异常退出靠任务重派收敛。process 节点类型仅预留，当前执行形态见 [process.md](process.md)。

## 结构与约定

### 节点模型（sys_node）

| 关注点 | 约定 |
|---|---|
| 身份 | `node_id` = 节点启动时生成的 uuid，**不持久化**；节点重启即新身份。代价（重启引发在跑任务重派 churn、无法关联“同一台机器”）已确认接受 |
| 注册 | 节点启动后主动向 admin 发起 gRPC `Connect` 双向流；admin 以流绑定 `node_id`，`INSERT ... ON CONFLICT (node_id) DO UPDATE` 完成注册与复活 |
| 心跳 | 走 gRPC 流上 heartbeat（10s），携带负载快照（在跑任务数）；admin 内存维护 `last_seen`，超时判死；**心跳不写库** |
| 事实源 | **admin 内存为准，sys_node 是镜像**（后台展示用）；admin 重启后花名册短暂空窗，启动时按内存目录校正遗留在线行，节点重新注册后恢复在线 |
| 状态 | 只有 `online`（运行中）/ `offline`（已下线）；offline 是删除前的短暂墓碑态（防瞬时抖动误删），admin 随后清删行 |
| device | jsonb 硬件信息（ipv4/ipv6/host/mac/cpu 核数/内存/磁盘/带宽等），节点自报、尽力提供、可空——仅展示与容量评估，**不作调度依据**（mac/带宽在云与容器环境常不可得，调度依赖的数据必须可靠） |
| ip / port | 仅展示/诊断（可由连接远端地址或节点自报填充）；**不作调度依据**——gRPC 由节点主动连 admin，节点不监听入站端口 |
| extra | jsonb 扩展信息（注册时自报）；新增约定键须先与项目所有者确认 |

### 任务模型（sys_task）

- **粒度 = 任务包**：一个渠道一轮一行任务；`task_detail`（jsonb）装任务全部内容（channel_id、轮次类型、批量上限、时间窗、运行上限快照等）。**不逐条建任务**——详情回填一轮数千条，逐条建行差三个数量级；包内推进靠业务表 `exec_status`，节点自治；
- **派发**：`sys_task.node_id` 为 NOT NULL，因此 admin 先选节点，再 `INSERT sys_task`（`pushing` + 新 token），随后通过该节点的 gRPC 流下发 `task_dispatch`；写流成功置 `pushed`，失败置 `push_failed`；
- **派发 token（必需）**：每次派发生成唯一 token 写入 `extra`；节点所有状态、进度与终态更新都必须带 `dispatch_token=@token` 条件；admin 重派时生成新 token。没有 token，旧节点的迟到终态会在新节点已进入 `running` 后覆盖新进度；
- **节点直写状态**：crawler 直接 UPDATE `sys_task` 维护运行状态与进度（与直写业务表同模式），不经 admin 接口；终态通过流上 `task_result` 唤醒 admin（携带 token）；
- **node_id 不建外键**：节点行会被清删而任务行还在，只存引用；
- **状态时间不入列**：各状态时间戳、进度、`fail_count`、派发 token 全记 `extra`；`update_time` 随状态与进度回报更新，兼对账超时判据。

### 状态机

admin 写推送系 / 取消 / 重派，节点写运行系与终态：

| 状态 | 写入方 | 语义 |
|---|---|---|
| `pushing` 推送中 | admin | 任务已落库，正在推送 |
| `push_failed` 推送失败 | admin | 推送未送达（重试或改派） |
| `pushed` 推送成功 | admin | 已写入下行流，等待节点接手 |
| `running` 运行中 | 节点 | 执行中；每批回报进度，touch `update_time` |
| `run_failed` 运行失败 | 节点 | 本轮执行失败，待 admin 重派 |
| `success` 运行成功 | 节点 | **终态** |
| `abandoned` 失败放弃 | admin | **终态**：整轮到期或按本文「重派与取消」放弃 |
| `cancelled` 已取消 | admin | **终态**：取消任务。暂停渠道不隐式取消任务 |

### 防竞态写入

节点写终态用条件更新：

```sql
UPDATE sys_task SET status='success', ...
WHERE id=@task
  AND node_id=@node
  AND status='running'
  AND extra->>'dispatch_token' = @token;
-- 影响行数 0 → 状态或派发代次已变（取消/重派），放弃写入
```

条件同时覆盖两个场景：取消通知丢失时节点写终态自然发现被取消、安全收敛；重派后旧节点的迟到终态因 token 不匹配而不会覆盖新节点进度。仅靠 `status='running'` 不够——新节点重派后也会进入 `running`。

## 核心流程

### 注册与心跳

注册、心跳与节点标识见本文「节点模型」。断流立即从在线目录移除，名下任务等待对账。保持连接却超过心跳期限时，先复核最后活跃时间，确认失联后关闭旧流并检查其非终态任务。

### 渠道调度

`channel.schedule` 使用 JSON 对象。省略布尔键 `enabled` 视为关闭。启用时必须选择一种模式，拒绝未知键、重复键、混用及不合法的停用配置。

- `interval_seconds` 为正整数秒。无历史时立即执行，此后从上次建单时间计算。
- `cron` 与 `timezone` 必须成对提供，分别最多 256 和 255 个字符。时区使用系统可解析的 IANA 标识或 UTC。五段依次为分、时、日、月、星期，取值分别为 0–59、0–23、1–31、1–12、0–7（0 和 7 均为周日）。支持数字、星号、逗号列表、升序闭区间及星号或区间上的正步长，步长上限为该字段的取值总数。日与星期均受限时任一匹配即可。
- 用数据库时间判断到期，从渠道最近更新所在分钟开始，排除已经建单的分钟。错过多个触发点合并为一轮。夏令时跳过不存在的本地分钟，回拨重复分钟只认第一次。恢复规则见本文「调度进度」。前端展示时区不参与计算。

### 派发

admin 读 `channel.schedule` 生成渠道轮任务包 → 按本文「渠道任务执行配置」选节点 → 落 `sys_task`（`pushing` + 新 token）→ 流上 `task_dispatch` → 成功置 `pushed`，失败置 `push_failed`。同一渠道同一时刻只派发一个任务（建单复核见本文「调度进度」）；同源站跨渠道的 QPS 叠加由 crawler 的 host 级限流兜底。

### 调度进度

按 [0024-scheduling-recovery.md](../20-adr/0024-scheduling-recovery.md)，`sys_channel_schedule` 每个渠道一行，记录最近建单的数据库时间，随建单在同一语句中单调推进。取消、重试、终态清理均不回退。删除渠道才移除对应进度。升级时从可识别的现存任务回填，启动时兼读历史并取较新时间。升级前已清除的历史无法还原，切换前先核对长周期渠道。

依据 [0033-crawl-continuity.md](../20-adr/0033-crawl-continuity.md)，进程内互斥和启动恢复仅作预检。首次建单在 PostgreSQL 读已提交事务中锁定渠道行，复核启用状态和配置版本。取得锁后用新语句检查同渠道非终态任务。自动建单还以最新持久进度和数据库时间复核原间隔或日历计划，防止其他管理端的任务已结束而本地缓存落后。手动建单免周期检查，仍互斥并推进同一进度。提交后才下行。重派不新建任务。按 [0034-operational-continuity.md](../20-adr/0034-operational-continuity.md)，自动与人工重派也在同一渠道锁内，以新语句排除自身后复核其他非终态任务。有冲突不改变节点、状态、次数或代次，不下行，告警列出冲突编号。到期终结与人工取消仍按原规则处理。继续用 task_detail 的渠道号，不增加列。保护范围为同库同 schema 的建单，节点目录、探测与取消路由仍在各自进程内。

`sys_article_job.request_id` 是可空且唯一的重放请求编号。旧行、增量及未提供编号的重放保持空值，作业清理同时释放编号。

`sys_article_job` 存储批次进度、跳过数、最近游标推进时间 last_progress_at（旧作业和未推进时为空）、最近人工恢复时间 resumed_at（仅成功恢复时按数据库时间记录，旧记录为空）、连续存储故障次数、失败详情及输入时间、脱敏错误与下次重试时间，属于独立加工进程，生命周期见 [process.md](process.md)「周期与重放作业」，不参与采集互斥或节点重派。

### 时间基准

[0020-database-clock.md](../20-adr/0020-database-clock.md) 规定渠道到期判断、无活动超时和终态任务及离线节点的保留期以 PostgreSQL 当前时间为准。扫描预检每轮读取一次，建单在取得渠道锁后重新取时，清理批次共用截止时间。调度启动恢复和运行中建单都取任务实际创建时间。读取失败时不得回退到宿主机时间。进程内心跳与探测间隔仍由本地计时。

### 对账

按 [0027-recovery-and-observability.md](../20-adr/0027-recovery-and-observability.md)，扫描超过无活动超时或整轮时限的非终态任务。新任务在 `task_detail.max_runtime_seconds` 冻结整轮时限，从原始建单时间起算，含排队、手动重试和重派，进度更新不延期。旧包缺省按 86400 秒对账。归属和代次可核对时，到期优先尝试转 abandoned，异常条件见本文「连续运行与异常包」。crawler 对含时限的任务在接单、每批写入和终态更新时核对数据库时钟。

扫描续读与异常行处理见 [admin.md](admin.md)「对账与节点判死」。

未到整轮时限的 pushing、pushed、running 逐次探测。任一应答仍持有就保留。发送失败、超时或断线均表示未知。所有尝试均明确答复未持有且至少两次，才确认任务无人持有。单次配置收到明确否定后追加一次复核。启用渠道优先改派其他兼容节点，确认无人持有且没有接手节点则转 abandoned。其他情况见本文「重派与取消」。

终结必须匹配扫描时的状态、任务包、进度时间和派发代次。成功后释放对应渠道，记录原因并尽力通知原代次取消。失败表示先前快照已失效，禁止释放新持有者。后续由正常计划或手动采集另行建单。

### 重派与取消

依据 [0035-queue-progress.md](../20-adr/0035-queue-progress.md)，暂停期间保留原任务、派发代次和次数，恢复后仍在原时限内的任务可继续对账。退役后禁止再次派发，明确失败或经探测确认无人持有的任务转 abandoned。节点失联或探测超时本身不能证明无人持有。两种状态均不主动打断在途执行，整轮到期仍优先按原规则终结。对账写入按渠道行锁与原派发条件复核，锁前观察失效时留待下次核对。以下自动重派规则适用于启用渠道，旧包无关联渠道行时保留原兼容路径。

- 自动重派优先其他兼容节点。仅周期对账在无活动超时后，且状态为 `push_failed` 或 `run_failed`、没有其他兼容节点时，允许原在线兼容节点重试。判死、推送中或探测超时不允许原节点回派。
- 自动对账发现失败或节点判死 → 回退状态重发（`fail_count+1`）；达上限（默认 3）转 `abandoned` 终态，防坏任务无限重派占住渠道互斥位；
- 取消：admin 改状态为 `cancelled` + 流上发 `task_cancel`（快路径）；节点收到后取消当前执行上下文，并在每批 / 每页 / 每次请求前检查取消。通知丢失由条件更新兜底，但这只阻止状态写入，不阻止已开始的执行，因此取消检查点必须显式实现；
- 依据 [0036-request-and-recovery.md](../20-adr/0036-request-and-recovery.md)，列表、后续页和详情取得主机许可后，发送前重新读取任务，核对编号、节点、运行状态、派发代次和截止时间。失效或无法核实时释放本次许可并停止，不记内容失败。渠道暂停不撤销在途任务。复核与 HTTP 发送之间不持有数据库事务，仍可能遇到复核刚通过时的取消；
- 取消后是否补发新任务包由调度另行决定，不混入取消变迁。

首次建单、人工重试和对账重派的下行回执处理见 [admin.md](admin.md)「调度」。

### 手动触发

从启用渠道手动新建列表轮，允许未设置定时计划。手动和定时共用同一建单入口、互斥与进度，已有非终态任务或无兼容节点时拒绝新建。手动重试只改变原任务代次。

### 手动重试

[0019-manual-task-retry.md](../20-adr/0019-manual-task-retry.md) 只允许 `push_failed`、`run_failed` 的渠道列表轮从原任务回到 `pushing`。渠道须处于 active，无同渠道其他非终态任务。手动重试须在整轮时限内，不要求开启定时调度，按原任务能力要求选择负载最小的兼容节点，允许原节点。无匹配节点时原状返回。

保留 ID、创建时间、任务包、自动重派次数和已有资源的退避规则，更新归属、派发令牌与重派时间，清除上次错误。无快照旧任务仍走原兼容路径。人工操作、自动重派与放弃都以读取时的状态、更新时间和派发代次为条件，过期操作不再下发。重新推送失败仍回写 `push_failed`。所有终态保持不变。

### 故障行为

| 场景 | 行为 |
|---|---|
| admin 宕机 | 节点继续执行已领任务并写库，新任务停发。重启后从非终态任务恢复互斥，建单时间按本文「调度进度」恢复，在线列表等待重新注册 |
| 节点宕机 | gRPC 流断开 / 心跳超时判死 → `sys_node` 置 offline 墓碑后清删；名下非终态任务按本文「重派与取消」处理 |
| 网络抖动 | 流自动重连。旧执行可能仍在进行，数据库按任务归属和派发代次拒绝过期写入 |
| 推送丢失 | 流断开导致 `task_dispatch` 未送达，任务停在 `pushing` / `push_failed`；超时后对账，自动重派按本文「重派与取消」选点 |

### 任务表治理

admin 定期 DELETE 终态且 `update_time` 超过 N 天（默认 7 天，配置）的行；**非终态行永不清**（对账对象）。量级 = 渠道数 × 轮次频率，撑不起按天分区，普通 DELETE 够用。

### 重派安全前提

对账重发模型成立的架构级假设：**任务重复执行无副作用**——overwrite 模式 upsert 幂等、append 模式 `record_key` 含时间窗（见 [data-model.md](data-model.md) 的写入规则）。crawler 实现必须保证此性质。

### 巡检样本

`sys_monitor_sample` 为后台监控独占的汇总表。以数据库时间的 UTC 五分钟起点作主键，同一时段保留首次成功写入的巡检结果。每次采样在同一语句清理本表实际采样时间早于七天前的记录。巡检中断时暂停清理，恢复后继续，不补历史。仅记录 [admin.md](admin.md)「运行诊断」列出的计数与时间，待办未知时保留空值。在线数与在跑合计取同一批采集连接，不保存节点标识、主机、告警正文或单条心跳。样本写入失败不撤销当轮告警，不参与调度恢复。

## 数据与接口

### gRPC 双向流

- HTTP/2 长连接：节点启动后主动 `Connect` 到 admin，按注册连接和心跳判定在线；**节点零入站端口**，admin 不需要直连节点；
- [0023-schedule-v1.md](../20-adr/0023-schedule-v1.md) 固定 v1。消息、字段号和 oneof 以 [scheduler.proto](../../src/k-spider-grpc/Protos/scheduler.proto) 为准。仅允许向后兼容的新增字段，不复用编号。任务 ID 是十进制字符串，节点 ID 为非空 UUID。首帧必须是注册，确认前不接单。无效注册返回 InvalidArgument，认证失败返回 Unauthenticated，断线按重连流程处理。
- 每端单写，单消息上限 4 MiB。节点上行队列最多 128 条，拥塞时等待可写，终态通知可丢失，由数据库复核补偿。探测回复只接受目标节点的当前连接。
- 任务包以 snake_case JSON 传输。渠道列表轮要求正整数 `channel_id`、`batch_limit`，`round_type=list`，时限见本文「对账」，执行快照见本文「渠道任务执行配置」。`extra` 使用非空字符串 `dispatch_token`、非负整数 `fail_count`，可选 `last_error` 和各迁移的 `*_at` 时间，保留未知扩展。
- 上行：`register` / `heartbeat`（10s，负载快照）/ `task_result`（终态唤醒）/ `probe_reply`；
- 下行：`register_ack` / `task_dispatch` / `task_cancel` / `probe_request`；
- 每连接写操作加锁序列化下行；节点断线后指数退避重连（1/2/5/10/30s），重连成功即重新绑定 `node_id`。

### 首条渠道执行边界

[0017-stats-channel.md](../20-adr/0017-stats-channel.md) 沿用 `channel_round` 的 `list` 包。节点收到消息时可能仍在 pushing，短暂等待 pushed，按任务、节点和派发 token 条件接单。以库内任务包为准。资源批次和每条详情提交前在同一短事务内校验 running 及派发归属并刷新进度，网络请求在事务外。终态先落库再通知，断线期间继续执行已领任务。探测仅对本机仍持有的任务应答存活。

### 节点适配器能力

按 [0016-adapter-registry.md](../20-adr/0016-adapter-registry.md) 扩展 Register。第 4 字段 `adapter_capabilities` 为可选消息，包含第 1 字段 `repeated string codes`。省略表示未报告，显式空消息表示没有适配器。只接受 crawler 声明，重复、空白或带首尾空白的编码返回 InvalidArgument。编码按大小写精确匹配。

能力仅存于当前连接，重连整份替换，下线即失效。只统计 admin 内存中在线的 crawler。存在匹配即显示支持节点；没有匹配时分别区分零在线、仍有节点未报告、所有节点均已报告且不支持。能力不写入节点表。依据 [0018-channel-execution.md](../20-adr/0018-channel-execution.md)，AdapterCapabilities 增加第 2 字段 `uint32 execution_version` 与第 3 字段 `repeated string allowed_hosts`。版本 0 表示不能读取新任务快照。

### 渠道任务执行配置

新任务在 `task_detail.execution` 写入 version（1）、source_adapter、detail_adapter、write_mode 及可选 crawl（见 [crawler.md](crawler.md)「渠道采集规则」），顶层 batch_limit 为本次详情上限，列表写入预算见同一规则表。其他扩展字段不随任务分发。建立任务时复核渠道更新时间。任务重派沿用已保存的 JSON，不重新读取渠道参数，crawler 复核渠道状态、归属、代次与执行期限。

首次派发和重派要求同一在线节点声明对应执行版本、两种适配器及所需域名。建单时先按本文「连续运行与异常包」处理历史待办偏好，再按运行任务数、节点 ID 排序。无匹配则等待，首次不建空单，重派不消耗额度。发送前复核当前连接。原有无 execution 的存量任务走原选点和渠道读取路径。

### 监听端点

[0022-node-transport.md](../20-adr/0022-node-transport.md) 要求管理端仅在回环 HTTP/1.1 监听。节点 HTTP/2 端口只允许调度流，隔离 REST 和静态文件。仅回环允许无凭据 h2c。非回环必须配置 TLS 证书和共享部署令牌，客户端校验证书链和主机名。令牌为 32–128 位 ASCII 字母、数字、下划线或短横线，随每次连接的 Authorization Bearer 元数据发送，校验先于注册。TLS 配置缺失或不配套时拒绝启动。配置键分见 [admin.md](admin.md)「配置」和 [crawler.md](crawler.md)「配置」。

### 数据表

系统设施表的物理结构见 [002_sys_tables.sql](../../db/002_sys_tables.sql)；语义与状态机以本文为准。节点直接访问数据库，调度令牌不得复用数据库凭证。

### 连续运行与异常包

依据 [0029-continuity.md](../20-adr/0029-continuity.md)，系统基线增加 sys_article_fault，保存 [process.md](process.md)「周期增量拒写」定义的隔离记录。sys_task.extra 的产出计数随对应采集事务累加，同一任务重派不清零。指标口径见 [admin.md](admin.md)「持续运行接口」。

可选的独立列表预算随 crawl 快照冻结，重派不读取新配置，见 [crawler.md](crawler.md)「渠道采集规则」。任务扩展 unlisted 在列表提交时按已扫描未保存数累加，discovery_limit_hit、scan_capped 在同一任务的任一次派发触发即保留。重派累计的是工作量，跨派发不作全局去重。统计和告警口径见 [admin.md](admin.md)「持续运行接口」。

建单仍须通过当前执行配置的全部能力检查。对标有 wait_host 的历史资源排除未到期、退避异常、存储隔离中、主机冷却或有未释放许可的条目。按 [data-model.md](data-model.md) 的领取顺序优先匹配最早可执行的适配器和域名组合。无匹配时仍按当前渠道选点。此偏好不能取代实际请求前的主机校验。

异常列表任务若能核对正渠道号、执行节点、非空派发代次、合法运行期限和状态，到期后按原任务条件终结。时限缺省沿用旧任务兜底。其他异常仅告警并由操作员核实取消，禁止用损坏快照派发。

### 采集故障与主机冷却

[0032-crawl-recovery.md](../20-adr/0032-crawl-recovery.md) 在系统基线引入两张表。sys_detail_fault 按资源保存当前拒写编号、输入摘要、次数、脱敏原因与重试时间。摘要覆盖列表原字节、资源键、适配器、写入方式与回填规则，不含进度时间。同输入拒写按 5、10、20、40 秒退避，第五次暂停。成功或人工恢复移除对应隔离，换版立即可选且不继承故障或操作编号。

sys_host_cooldown 以小写主机名为键，同库节点使用数据库时间。仅在请求前后执行短语句，按令牌占用主机，60 秒到期仍持有令牌表示释放未确认，禁止自动接管。review_id 是每次占用重新生成的公开恢复编号，独立于许可。released_token 仅用于内部辨认上次释放的提交应答丢失。人工核对只允许解除同编号、已到期且无有效冷却的占用。主机错误（含 HTTP 200 已识别的访问限制）至少等待一分钟，Retry-After 的日期或秒数更长时取更晚期限。历史详情与列表经过同一检查。只记录脱敏原因，不保存 URL 或凭据。

按 [0039-retry-cooldown.md](../20-adr/0039-retry-cooldown.md) 和 [0043-unreleased-host-retry.md](../20-adr/0043-unreleased-host-retry.md)，仅自动重派 run_failed 时核对冻结快照的第一页主机，内置统计局沿用固定主机。无可识别快照的历史任务沿用原判据。渠道锁后按数据库时间判断，冷却未结束或许可已到期仍有令牌时，保留状态、代次、更新时间和失败次数。尚未到期的短时占用不触发此保护。等待期间仅 skip 可继续回填，须有可领取的其他主机详情，目标节点具备相应域名及两个适配器，且详情主机无冷却或占用。阻塞解除后重新参与对账。原有整轮期限、次数上限、暂停、退役、手动重试及网关许可继续生效。

sys_task.extra 的 completed_pages、failed_page、list_complete 和 list_stop_reason 描述最新派发的追新列表进度，接单时重置，已提交页面与产出同事务推进。部分结果不能代表未扫描的数量。

### 节点容量与周期快照

按 [0037-workload-and-acceptance.md](../20-adr/0037-workload-and-acceptance.md)，管理端在渠道锁后以节点为单位串行核对派发容量。pushing、pushed 和 running 占用名额，失败等待重派与终态释放。自动建单、手动执行和重派共享上限，换代时扣除原任务本身。心跳尚未更新且首选节点实际满载时，建单可改选其他兼容节点。重派仅在确认原记录未变且本次未换代时改选，每个候选最多试一次，仍须遵守原节点回派限制。未能分配时不更改派发代次、次数或调度进度。

系统作业表的增量心跳增加 next_lane（下一优先类）、fresh_pending、upgrade_pending、retry_pending、oldest_ready_at、upgrade_since 和 last_success_at。历史数据未知时为空。历史 retry_first 为真时下一批从新稿开始，否则从到期重试开始。新记录保留该字段供回退使用，重放仍使用独立游标与推进时间。

### 快讯任务断点

格隆汇按 [0048-inline-flashes.md](../20-adr/0048-inline-flashes.md) 将下一页数字稿号保存为 sys_task.extra.live_cursor，零表示本任务的窗口已提交完毕。每次提交页时同步写入，在原有派发代次锁内生效。相同任务重派保留先前成功页和断点，未提交的页重读。新任务从首页开始，依靠资源键排除存量。同花顺页码随新增内容漂移，重派从头扫描，不持久化页码。两种方式只覆盖指定窗口，不承诺跨窗口无遗漏。

## 配置

- 探测与重派参数由 admin 循环读取。整轮时限来自建单时的调度配置，参数入口见 [admin.md](admin.md)「配置」。
- 任务表保留天数（默认 7 天）走 admin 配置；
- 全局限速数值归 crawler 抓取配置（源/渠道级令牌桶），不在 admin 调度层，避免两处限流口径。

## 测试与守门

- 状态机、派发 token、条件更新、对账重派、取消检查点必须有测试；admin 侧已在 `tests/k-spider-admin-tests/` 覆盖状态机、同渠道互斥、任务生命周期与对账重派/放弃；
- 协议、故障演练与数据库回归的边界见 [testing.md](../30-guides/testing.md)。节点接入与日历调度分别按 [0011-node-access.md](../40-specs/0011-node-access.md) 和 [0012-calendar-schedule.md](../40-specs/0012-calendar-schedule.md) 验收。
- 文档与 DDL 的引用检查见 [testing.md](../30-guides/testing.md)「测试分层」。

[0045-json-article-sources.md](../20-adr/0045-json-article-sources.md) 的两组来源使用既有适配器编码与精确域名匹配，任务规则见 [crawler.md](crawler.md)「配对 JSON 文章」。不增加调度流字段。

## 待确认事项

| 事项 | 说明 |
|---|---|
| 生产环境对账参数 | 根据实测负载调优，默认值见 [admin.md](admin.md)「配置」 |

## 相关文档

- [system-overview.md](system-overview.md)、[data-model.md](data-model.md)、[auth.md](auth.md)：相邻契约；
- [admin.md](admin.md)：调度与对账的实现落点；
- [002_sys_tables.sql](../../db/002_sys_tables.sql)：系统设施表物理结构；
- [0022-node-transport.md](../20-adr/0022-node-transport.md)：传输与端口拆分决策；
- [0008-grpc-contract-project.md](../20-adr/0008-grpc-contract-project.md)：共享契约项目与生成代码。
