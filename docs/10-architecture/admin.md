# k-spider-admin 技术文档

> 状态：持续更新
> 最后更新：2026-12-31

本文定义 admin 服务的实现结构、调度/对账落点、REST/gRPC 与前端托管；调度语义与业务数据语义分别以
[distributed.md](distributed.md)、[data-model.md](data-model.md) 为准。模块状态以根
[README.md](../../README.md) 状态表为准。

## 定位与职责

旁路管理控制服务：中央调度、集群维护、REST 管理 API 与 web 前端托管。admin 不在数据链路上，不抓取、
不加工业务数据；它负责决定“谁在什么时候执行哪个渠道轮”，并把执行结果收敛回任务状态。
用户系统已按 [0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md) 暂缓移除：
REST 与页面匿名可访问，安全依赖绑定地址与网络隔离（见 [SECURITY.md](../../SECURITY.md)）。

当前已落地模块化单体：调度、对账、gRPC 节点服务、REST 与静态托管均在同一 ASP.NET Core 项目内，按目录与接口
约束边界（[0010-admin-modular-monolith.md](../20-adr/0010-admin-modular-monolith.md)）。

## 结构与约定

```text
k-spider-admin/
├── Hosting/          组合根：DI、配置校验、Kestrel 双端点、管道与健康检查
├── Scheduler/        调度循环、schedule 解析、同渠道互斥、节点选择、渠道命令
├── Reconciliation/   过期任务扫描、探测、重派、放弃、节点判死、清理
├── Tasks/            任务状态机、派发 token、admin 侧生命周期、节点/探测抽象
├── Grpc/             Connect 双向流、节点连接注册表、下行派发/取消/探测
├── Api/              REST 契约、查询服务、管理端点、异常中间件
├── WebHosting/       静态文件与 SPA fallback
├── Repository/       linq2db/PostgreSQL 数据访问、模型与 KDbException
└── Common/           JSONB 契约序列化、周期循环基类、日志事件、安全响应头
```

依赖方向：

- `Hosting` 依赖所有模块；`Common` 不依赖业务模块。
- `Scheduler`、`Reconciliation`、`Grpc` 通过 `Tasks/Abstractions` 访问节点与探测能力，对账还复用调度模块的选点与渠道互斥。任务仓储通过同一节点目录读取候选节点能力，供 [distributed.md](distributed.md)「采集故障与主机冷却」中的条件更新使用。
- API 只调用 `Tasks`、`Scheduler` 与查询服务；所有数据库访问收敛在 `Repository`。
- 后台循环和仓储按单例注册，数据库连接按操作创建。调度缓存、互斥映射和在线连接保留在进程内。跨进程建单复核见 [distributed.md](distributed.md)「调度进度」。
- 建单、进度复核、带锁状态迁移与配置写入共用 [PostgresRepositoryBase.cs](../../src/k-spider-admin/Repository/Postgres/PostgresRepositoryBase.cs) 的 `InTransactionAsync`。事务体异常时显式回滚，提交异常保留原始原因，供 [KDbException.cs](../../src/k-spider-admin/Repository/Exceptions/KDbException.cs) 判断是否可能已提交，或由 [PostgresConfiguration.cs](../../src/k-spider-admin/Repository/Postgres/PostgresConfiguration.cs) 识别约束冲突。回滚未确认时保守地按连接不可用处理，保留提交结果复核，见 [system-overview.md](system-overview.md)「事务故障」。
- 任务状态迁移只允许经过 `Tasks/AdminTaskService`；端点、对账与 gRPC 不直接拼状态更新。

节点连接注册表是**在线判定事实源**，`sys_node` 是镜像；`sys_task` 是任务状态事实源。节点直写 `running` /
`success` / `run_failed`，admin 只写推送系状态、取消、重派与放弃，并在收到 `task_result` 时校验 token、释放
同渠道互斥（[distributed.md](distributed.md)「任务模型」「防竞态写入」）。

## 核心流程

### 启动与监听

1. 加载配置并校验 Options。启动前的数据库自检见本文「文章与运行保障」。
2. 节点监视器启动时核对遗留在线镜像，与节点注册共用同一把锁。只把目录中没有连接的在线行置为 offline，保留原墓碑时间。数据库暂不可用时在下个健康检查周期重试。
3. 调度循环首次运行前按 [distributed.md](distributed.md)「调度进度」恢复最近运行时间，从非终态任务恢复互斥映射。恢复缓存时忽略无法识别渠道的历史，仍聚合同一渠道可读记录的最新建单时间。
4. REST 与 gRPC 使用分离的 Kestrel 端点：REST 为 HTTP/1.1，gRPC 为 HTTP/2；默认开发地址分别为
   `127.0.0.1:5094` 与 `127.0.0.1:5095`，端口与绑定地址走配置。

### 调度

调度循环按 [distributed.md](distributed.md)「渠道调度」「渠道任务执行配置」规划 active 渠道。到期时复核已有任务是否终结或已被清理，补偿完成通知丢失。定时扫描隔离渠道配置、单行写入及下发异常，日志只记渠道、阶段和错误类型。连接不可用等全库故障结束本轮，宿主取消立即退出。建单结果不明时，在同一渠道锁内复核持久化进度和非终态占用后才允许再次建单。

[SchedulerLoop.cs](../../src/k-spider-admin/Scheduler/SchedulerLoop.cs) 持有渠道锁并管理进度、互斥与下发。通过到期和在途复核后，[RoundAdmission.cs](../../src/k-spider-admin/Scheduler/RoundAdmission.cs) 仅根据配置与节点快照判定规则无效、等待或可建单。首次选点和库内明确拒绝满载后的换点都遵循 [NodeSelector.cs](../../src/k-spider-admin/Scheduler/NodeSelector.cs) 的历史回填偏好与容量限制。手动触发在建单前响应调用方取消，进入建单后继续完成下发或记录失败。

[ScheduleRule.cs](../../src/k-spider-admin/Common/Scheduling/ScheduleRule.cs) 只解析计划并按传入时间判断到期。[ChannelScheduleEvaluator.cs](../../src/k-spider-admin/Scheduler/ChannelScheduleEvaluator.cs) 保留调度入口。建单事务在取得渠道锁后重新读取数据库时间、进度和在途状态。巡检用采样时间减去宽限期，以最近产出为基准，不套用渠道配置生效时间。异常历史计划的降级判断只留在巡检。

[TaskRetryService.cs](../../src/k-spider-admin/Scheduler/TaskRetryService.cs) 在取得渠道互斥前响应调用方取消，换代与下发改用宿主停止令牌。条件更新未命中时，`RetryMiss` 根据复读结果决定返回值和是否释放互斥。原任务没有变化才复查渠道是否停用。只有确认原任务消失或终结才能按任务编号释放，避免与另一请求共享的互斥被误放。

[RedispatchContext.cs](../../src/k-spider-admin/Tasks/RedispatchContext.cs) 在等锁前从原任务包取渠道和列表主机，区分需要核对冷却的任务与可回填的任务。[PostgresTaskTransitions.cs](../../src/k-spider-admin/Repository/Postgres/PostgresTaskTransitions.cs) 依次锁定渠道和目标节点，容量检查通过后才构造更新参数。仅可回填的分支通过 `RetryNodeCapabilities` 读取一次当前连接，先验证冻结任务的执行能力，再从同一快照取允许域名和适配器。仓储无需枚举节点或操作连接。数据库在原条件更新中核对等待期限和历史资源，不增加查询。连接仍可能在取值后变化，下行时继续复核。判据见 [distributed.md](distributed.md)「采集故障与主机冷却」。

[AdminTaskService.cs](../../src/k-spider-admin/Tasks/AdminTaskService.cs) 取消时按任务编号更新非终态记录。预读后可能已重派，只有任务编号与所属渠道可用于释放本地互斥。更新成功后另读已取消的终态行，用该行的节点和派发令牌发送取消通知。复核不沿用调用方取消令牌。记录已清理或复核失败时不向预读节点补发，不改变已提交的结果。执行端检查见 [distributed.md](distributed.md)「重派与取消」。

推送失败、取消与放弃写入 `extra.last_error` 前，任务服务将原因限制在 2000 个 UTF-16 码元内。边界穿过代理对时舍弃整个末字符，空字符替换为 `U+FFFD`，避免诊断文本阻止状态更新。取消与放弃的成功日志使用同一份处理后的原因。

[DispatchDelivery.cs](../../src/k-spider-admin/Tasks/DispatchDelivery.cs) 只接收已取得派发权的任务包。下行一次后，使用原包编号和令牌经任务服务回写，分别返回发送结果和迁移结果。下行失败先按入口记录原因。取消和存储异常向上传递，公共步骤不换点、不重发、不释放渠道互斥。

| 派发入口 | 下行与回写的取消令牌 | 回写结果的处理 |
| --- | --- | --- |
| 首次建单 | 定时沿用扫描令牌，手动建单后不受浏览器断开影响 | 下行成功但回写冲突时记录诊断。正常返回已建任务编号，保留在途占用 |
| 人工重试 | 宿主停止令牌 | 仅确认失败落库才返回推送失败。发送成功但回写冲突时，仅接受同代的 `pushed`、`running`、`success`、`run_failed` |
| 对账重派 | 本次对账令牌 | 未命中不再改写，留待后续复核。达到上限时在发送前走放弃流程 |

### 对账与节点判死

扫描按 `update_time`、`id` 升序续读，每个节拍最多处理一批。遍历期间固定首次读取的数据库截止时间，到末页再从头扫描，避免新增过期任务使早先跳过的记录一直得不到复核。游标只存在于进程内，重启重新扫描。页内按探测轮次并行等待，单次最多同时等待 8 个应答，连接下行仍串行。先处理整轮到期项，其余状态迁移按扫描顺序执行。单条异常单独记录，全库异常保留游标供下一轮重试。无法解析的任务包按 [distributed.md](distributed.md)「连续运行与异常包」处理，失败计数异常时记录编号。

调度、对账和清理的时钟来源见 [distributed.md](distributed.md)「时间基准」。

`ReconciliationLoop` 按 [distributed.md](distributed.md)「对账」处理失联和超期。
`NodeHealthMonitor` 按心跳超时把节点写为 offline 墓碑，名下任务按 [distributed.md](distributed.md)「重派与取消」对账。
`TaskCleanupLoop` 分批删除终态任务与过期 offline 节点，非终态行永不清理。

### gRPC 节点通道

[SchedulerGrpcService.cs](../../src/k-spider-admin/Grpc/SchedulerGrpcService.cs) 的 `Authenticate` 和 `PrepareAsync` 依据 [distributed.md](distributed.md)「gRPC 双向流」校验凭据、首帧与能力。此时连接还未发布。`TryPublishAsync` 在 [NodeLifecycle.cs](../../src/k-spider-admin/Tasks/NodeLifecycle.cs) 的同一节点锁内依次写在线镜像、发送确认帧、替换注册表连接。读循环不持有这把锁。探测按节点与请求编号共同匹配。

管理端停机时中断首帧等待和已注册流的读取。连接准备完成后统一由 `DisconnectAsync` 在节点锁内按引用注销。没有在线连接时标记离线。若替换未成功且原连接仍在，按它的类型和设备恢复镜像。其他连接已经接管时保留其镜像。清理不沿用请求取消令牌，写库失败记录日志。

### REST 管理 API

REST 分组和实现状态见本文「REST 端点状态」。
渠道、任务、原始资源和资源下的详情列表共用 [PageResult.cs](../../src/k-spider-admin/Repository/Models/PageResult.cs) 的分页规则。页码至少为 1，页大小限制在 1 到 100。文章及作业历史先校验输入，非法分页直接拒绝。

渠道、任务、原始数据和作业历史由 [PostgresRepositoryBase.cs](../../src/k-spider-admin/Repository/Postgres/PostgresRepositoryBase.cs) 在一条语句内按相同条件计数和取页。偏移量用 64 位整数，计数结果左连接当页，空主键只承载总数，超过末页时返回空列表。文章检索沿用独立查询，共用结果映射。快照只覆盖一次查询，翻页请求能看到后续提交。

用户系统暂缓期间管理页面与 REST 匿名可访问（ADR 0014），无会话与 CSRF；安全响应头与统一异常边界保留。

### 前端托管

`wwwroot` 提供 web 构建产物，带 hash 的静态资源长缓存；SPA fallback 只接管非 `/api`、非 gRPC 路径。
构建产物由 [dev-workflow.md](../30-guides/dev-workflow.md) 的 `build-web.sh` 复制。

## 数据与接口

- 从 `channel` 生成调度任务，分类仅用于组织和筛选；读写 `sys_node` / `sys_task` 维护节点与任务状态；
- 用户系统暂缓期间不读写 `sys_user`（ADR 0014）；未来认证设计见 [auth.md](auth.md)；
- 业务数据查询按 web 首期需求与 [data-model.md](data-model.md) 的语义设计，不在 admin 另建一套数据定义；
- 任务包与扩展键见 [distributed.md](distributed.md)「gRPC 双向流」。
- 数据访问选型与边界见 [0011-admin-data-access-linq2db.md](../20-adr/0011-admin-data-access-linq2db.md)。

### REST 端点状态

| 端点组 | 状态 | 说明 |
| --- | --- | --- |
| `/api/channels`、`/api/channel-categories` | 已实现 | 分类与渠道维护、暂停/恢复见本文「配置维护」，手动建单见本文「文章与运行保障」 |
| `/api/tasks`、`/api/nodes` | 已实现 | 任务查询、取消与手动重试，节点镜像查询 |
| `/api/health` | 已实现 | 数据库健康检查；匿名可访问 |
| `/api/overview` | 已实现 | 渠道/任务/节点统计与最近失败；DTO 见 [0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md) |
| `/api/raw-data/*` | 已实现 | 只读分页；列表不含 raw，详情返回 base64；DTO 见 [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md) |
| `/api/articles`、`/api/article-jobs`、`/api/operations` | 已实现 | 见本文「文章与运行保障」 |
| `/api/host-reviews`、`/api/detail-faults`、`/api/article-faults` | 已实现 | 见本文「持续运行接口」 |

### 手动重试接口

`POST /api/tasks/{id}/retry` 无请求体，执行条件见 [distributed.md](distributed.md)「手动重试」。成功返回 204，表示派发已受理，最终状态通过任务查询读取。任务不存在返回 404 not_found。状态不符、渠道不可用、任务参数无效、互斥冲突或没有兼容节点返回 409 conflict。下行失败且已写回推送失败时返回 503 dispatch_failed。错误消息可直接展示。

### 适配器目录

统计局渠道复用下述目录与配置接口，采集任务边界见 [distributed.md](distributed.md)「首条渠道执行边界」。

`GET /api/crawler-adapters/catalog` 提供只读视图。响应 `items` 数组按类型与编码排序，每项包含 code、name、type、parserCode、description（可空，包含参数说明）、updateTime、channels（id、channelName、asSource、asDetail）和 supportingNodeIds。相同渠道在两个角色引用同一编码时合并。顶层 onlineCount、reportedCount 分别统计在线和已报告的 crawler。节点信息按 [distributed.md](distributed.md)「节点适配器能力」聚合，无能力时仍可查看历史条目。渠道选项接口保留原字段并附带 description。目录无写端点。附加的 executionNodes 提供在线节点 nodeId、executionVersion 和 allowedHosts，供配置时检查同一节点能否执行。

### 加工积压和节点上限

运行保障响应增加可空的 `incremental`。未收到新版周期快照时为空，否则返回 freshPending、upgradePending、retryPending、oldestReadyAt、upgradeSince 和 lastSuccessAt。分项统计与时间规则见 [process.md](process.md)「周期与重放作业」。`Admin:Monitoring:ArticleBacklogHours` 默认 24，范围 1 至 87600。最老等待达到阈值时独立告警。日志按规则和对象识别同一故障，数量和描述变化只更新提示，故障消失才通知恢复。

`Admin:Scheduler:MaxInFlightPerNode` 默认 4，范围 1 至 128。[AdminServiceCollectionExtensions.cs](../../src/k-spider-admin/Hosting/AdminServiceCollectionExtensions.cs) 将验证后的容量传给任务仓储。选点根据同一配置排除已报告满载的节点，最终持久化复核见 [distributed.md](distributed.md)「节点容量与周期快照」。

[TaskStatusSql.cs](../../src/k-spider-admin/Repository/Postgres/TaskStatusSql.cs) 从 [AdminTaskStatus.cs](../../src/k-spider-admin/Tasks/AdminTaskStatus.cs) 和 [TaskStateMachine.cs](../../src/k-spider-admin/Tasks/TaskStateMachine.cs) 生成仓储查询的状态列表。渠道占用和对账看非终态，节点容量看节点可能仍持有的代次。总览和巡检把已放弃的任务计入失败，人工重试不包含放弃。

### 配置维护

渠道配置保存和任务规划共用 [crawler.md](crawler.md)「渠道采集规则」校验。无节点时可先保存，无效规则返回 validation。

[0015-channel-configuration-and-reading.md](../20-adr/0015-channel-configuration-and-reading.md) 扩展既有查询与启停。以下路径以 `/api` 为前缀，沿用匿名边界，仅在隔离环境开放。

- `GET /crawler-adapters` 返回目录数组（code、name、type、description）；列表选 source，详情选 detail 或与列表同码。原有未登记编码允许原位保留。
- `/channel-categories` 与 `/channels` 集合 POST 新增，成员 `/{id}` PUT 完整更新、DELETE 删除。新增返回 201 和 `{id}`，其他写入成功返回 204。两个集合都支持 GET，分类返回树节点数组，渠道返回分页。GET `/{id}` 按主键读取单项。
- 分类输入 parentId（根为 null）、name（非空单段）、sortNo（整数）、status（active / disabled）。服务端接管 path，新建或改名取名称为路径段，移动沿用原段，事务内更新后代路径。分类状态仅作组织标记。只删无子分类且无渠道的分类。
- 渠道 PUT 可携带读取时的 expectedUpdateTime（带时区的 updateTime 原值），在同一条更新中按数据库精度核对。版本不符返回 409 conflict，省略或空值延续原调用。新增忽略该字段。保存和暂停、恢复均推进版本。
- 渠道输入 categoryId、channelName、sourceAdapter、detailAdapter、writeMode、retentionDays、status、scheduleJson、extraJson，字段与查询同名，JSON 均为对象文本。调度沿用本文「调度」，扩展参数中的凭据仅允许引用，采集规则不得含密钥。新建为 active / paused，退役经 PUT 设置 retired，不能重新编辑。只删无资源、无现存任务引用的渠道。既有暂停、恢复与编辑退役互斥。
- 输入不合法返回 400 validation，目标不存在返回 404 not_found，路径或同类渠道重名、成环、关联冲突与退役后修改返回 409 conflict。错误沿用 ApiError；不回显请求体。

### 文章与运行保障

- `POST /api/channels/{id}/run` 遵循 [distributed.md](distributed.md)「手动触发」，成功建单返回 202 和 taskId。渠道不存在返回 404 not_found。非启用、版本变化、已有任务、节点满载或不匹配返回 409 conflict，配置非法返回 400 validation。实际执行状态以任务详情为准。
- `GET /api/articles` 接受 page、pageSize（默认 1、20，上限 100）、channelId、status（success 或 failed）、q（最多 200 字）。标题和正文按字面子串匹配，按更新时间、编号倒序，返回 items、page、pageSize、total。条目包含 id、detailId、sourceId、channelId、channelName、title、sourceUrl、status、failCount、lastError、nextRetryAt、updatedAt、inputState。status 是上次加工结果。inputState 取 current（成功详情的来源、解析器、版本及输入更新时间均匹配）、pending（支持但待更新）或 unsupported（当前输入不可加工）。无结果的详情只进入监控统计。`GET /api/articles/{id}` 另含 body，缺失返回 404。
- 重放可带 requestId（非全零 UUID，全零返回 400）。作业保留期间同键同区间返回原 202 和编号，不重置进度，同键不同区间返回 409 conflict。省略、空值或新键按新意图入队。
- `POST /api/article-jobs` 接受 fromId、toId 正整数闭区间，返回 202 和作业 id。非法范围或筛选返回 400 validation。`GET /api/article-jobs` 最多返回 100 项，待执行优先，再按最近更新和编号降序，字段为 id、kind、status、fromId、toId、lastId、succeeded、failed、updatedAt、createdAt、skipped、storageFailures、storageDetailId、lastError、nextAttemptAt、lastProgressAt。执行边界见 [process.md](process.md)「周期与重放作业」。
- `GET /api/article-jobs/history` 返回分页对象，分页参数同文章列表。可组合 id（正整数）、kind（incremental / replay）、status（queued / paused / completed），先筛选再按编号倒序分页。`POST /api/article-jobs/{id}/resume` 仅将暂停的重放重新排队，成功 204，编号非法 400，不存在 404，状态冲突 409。
- `GET /api/operations` 返回 onlineNodes、pending、lastCycleAt、failedArticles、queuedJobs、pausedJobs、retryingJobs、oldestQueuedAt、waitingArticles、unsupportedDetails、channels 和 alerts。在线数以当前采集连接为准。待办和最近周期时间在首次巡检前为空。失败文章只计匹配当前输入的失败，等待加工统计成功详情中可解析但缺少当前结果的数量，未支持统计其余无解析器的成功详情。排队含退避中的作业，最早等待时间取排队作业的最早创建时间。
- 渠道包含 channelId、name、lastSourceAt（原资源更新时间）、lastAttemptAt（最近建单或资源操作）、lastSuccessAt（最近成功详情写入）、lastAddedAt（最近新增详情）、lastSuccessfulRoundAt（保留历史内最近成功轮次，含无新增）、inactiveTaskId（无进展任务）、abandonedTaskId（最近一轮放弃时的任务）、retentionDays、expiredSources、affectedDetails、affectedArticles、stale、repeatedFailure。到期影响见 [data-model.md](data-model.md)「保留与归档」。
- 保持 `/api/health` 探活含义。admin 在监听前通过 [PostgresSchemaCheck.cs](../../src/k-spider-admin/Repository/Postgres/PostgresSchemaCheck.cs) 检查业务与系统基线中各表的主键列、节点、目录、原文、调度和加工所需列名与类型，以及写入依赖的唯一键，异常阻止启动。独立巡检按阈值生成控制台和日志告警，详情见 [0026-operational-safeguards.md](../20-adr/0026-operational-safeguards.md)。

### 分渠道文章质量

[0046-channel-article-quality.md](../20-adr/0046-channel-article-quality.md) 的 `GET /api/operations/article-quality` 返回按 channelId 升序的数组，含 name 和无数据渠道。每次请求一个数据库快照，不拉取正文。sources、sourceFailures 按资源渠道计总数和失败数。以下均按详情渠道统计。

- details 只计采集成功的详情。readable 为匹配当前输入的成功文章，failed 为当前加工失败，waiting 为支持加工但尚无当前结果，unsupported 为没有匹配解析器。四项之和等于 details。
- readableRate 为 readable 除以 details 的比例，分母为零时为空。lagP95Ms 取可读文章最近加工更新时间减详情更新时间的非负毫秒差，按离散第 95 百分位统计，无有效值时为空。重放或换版会刷新该值。
- sampleSourceId、sampleDetailId 为不可读详情中编号最小一条的资源与详情编号，缺失时为空。原文核对仍走已有只读接口。

### 文章阅读筛选

按 [0047-publication-time.md](../20-adr/0047-publication-time.md)，文章列表与单篇返回可空 publishedAt。列表可传 publishedFrom、publishedTo，格式为 yyyy-MM-dd，按东八区自然日含首尾日，可单边过滤。时间未知的行仅在无日期条件时返回，格式无效、越界或起日迟于止日返回 400 validation。日期参与检索排队分组，排序不变。

[ArticleQueryRules.cs](../../src/k-spider-admin/Api/Queries/ArticleQueryRules.cs) 按原始输入检查关键词长度后去掉首尾空白，将两端的东八区零时换算为 UTC，以时间参数参与分组和数据库查询。结束日的次日边界由数据库加 24 小时，避免受会话夏令时影响或在应用端溢出。对照见 [measurements.md](../30-guides/measurements.md)「日期筛选与并发取消」。

列表的 matchContext 为可空纯文本。仅关键词查询返回标题优先、否则正文的首次命中及前后各至多 40 个字符。无关键词、未命中和单篇查询为空。列表不返回完整正文字段。

### 文章关键词查询

一至两个基本汉字（U+4E00 至 U+9FFF）按原文直接作字面匹配。标题和正文分别检查原字段字节数至少达到原词的字节数，任一字段命中即返回。这些字符没有大小写，且短词无法利用连续三个字符缩小候选集。其余关键词仍走原折叠表达式，保留试验索引适用性。

[PostgresArticleRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresArticleRepository.cs) 保留数据库区域设置下的大小写折叠，转义通配符，仅物化匹配的文章编号与时间，单条语句内共享总数与当页快照。[ArticleSearchQueue.cs](../../src/k-spider-admin/Repository/Postgres/ArticleSearchQueue.cs) 在每个仓储实例中按关键词原值、页码、页大小、渠道与状态分组。首个读者直接执行，执行期间到达的相同请求合并到下一组，等本次查询结束再取新快照。没有关键词或条件不同的请求独立执行。

等候时不持有数据库连接。某个读者取消不会中断同组其他读者，全部取消才撤销该组。查询失败只传给本组，后续组重新执行。完成后不缓存页面。回归见 [ArticleSearchQueueTests.cs](../../tests/k-spider-admin-tests/ArticleSearchQueueTests.cs) 和 [ArticleSearchLiveTests.cs](../../tests/k-spider-admin-tests/Live/ArticleSearchLiveTests.cs)。

### 运行诊断

[PostgresOperationsRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresOperationsRepository.cs) 在同一连接依次读取聚合、在途任务和主机等待。聚合查询为全部渠道、文章和作业提供同一快照与采样时间。在途查询从同一批任务识别异常与冲突，主机等待另查。后两次查询可见各自开始前的新提交，不回填聚合结果。并发验证见 [OperationsSnapshotLiveTests.cs](../../tests/k-spider-admin-tests/Live/OperationsSnapshotLiveTests.cs)。

[PostgresOperationsRows.cs](../../src/k-spider-admin/Repository/Postgres/PostgresOperationsRows.cs) 按来源分组映射具名列。没有渠道时也保留心跳和重放进度。最近任务和最近一份报告分别定位，见 [MonitorLiveTests.cs](../../tests/k-spider-admin-tests/Live/MonitorLiveTests.cs)。[OperationsAlerts.cs](../../src/k-spider-admin/Reconciliation/OperationsAlerts.cs) 使用 [OperationsModels.cs](../../src/k-spider-admin/Repository/Models/OperationsModels.cs) 的 `OperationsMetrics` 评估告警。

[PostgresOperationsRecovery.cs](../../src/k-spider-admin/Repository/Postgres/PostgresOperationsRecovery.cs) 让详情隔离与主机许可的查询和恢复共用各自的核对条件。[PostgresMonitorHistory.cs](../../src/k-spider-admin/Repository/Postgres/PostgresMonitorHistory.cs) 负责采样、过期清理和趋势查询。

[OperationsMetricsSql.cs](../../src/k-spider-admin/Repository/Postgres/OperationsMetricsSql.cs) 在同一条 SQL 中按详情所属渠道与到期资源所属渠道分组。文章仅投影匹配和计数所需列，按详情编号有序读取，便于沿已有索引归并，再关联到期资源。实际执行计划由数据库选择。资源数独立统计，避免遗漏没有详情的资源或重复计算多详情资源。到期比较使用两个时间点相减得到的时长，跨夏令时仍按每天 24 小时计算。历史时间、非成功资源的重试校验、等待主机的标记分别聚合。后台巡检关闭到期预览，页面与巡检都不跨请求缓存。查询对照见 [measurements.md](../30-guides/measurements.md)「巡检聚合与快照边界」「大库查询对照」和「并发检索与运行保障临时写入」。

巡检按结果分类，`waiting` 包含因拒写隔离或重放阻塞而暂不能处理的缺失、过期结果。当前失败即使已经到期也只计入 `failed`。判断结果是否过期与加工端共用 `ArticleInputs.MissingOrStale`，可执行待办另见 [process.md](process.md)「周期与重放作业」。

按 [0042-schedule-wait.md](../20-adr/0042-schedule-wait.md)，启用定时渠道到期且无在途任务，选点因无在线采集节点、执行能力不符或匹配节点满载（含库内复核）失败时，产生 warning 级 `schedule` 告警。key 为 `schedule:{channelId}`，携带 channelId 和当前原因。相同等待去重，原因变化时更新提示，建单即解除。手动失败不生成该告警。只读查询使用本进程最近一次调度观察，下一次扫描发现计划无效、未到期、渠道停用或已有任务时清除，重启后重新观察。

按 [0040-monitor-samples.md](../20-adr/0040-monitor-samples.md) 保留原字段。GET /api/operations 的 alertItems 与 alerts 同序。每项含 key（沿用日志去重键）、code（规则名）、severity、message 和可空的 channelId、taskIds、sourceId、jobId、host。需优先人工核对的离线、加工心跳异常、暂停、异常任务、冲突、无进展、放弃、连续采集失败及许可未确认标 critical，其余标 warning。级别只用于分组。

GET /api/crawler-adapters/catalog 的 nodeLoads 逐个列出在线采集连接的 nodeId、runningTasks（最近心跳在跑数，注册时初值为零）、maxInFlight（调度配置上限）和 lastSeen（注册或心跳时间）。与能力上报无关，不抵扣已下发但尚未反映到心跳的任务。

GET /api/operations/trends?window=24h 返回含当前时段在内按 UTC 对齐的 288 个五分钟点，window=7d 返回 168 个小时点，每小时取最后一个样本。省略按 24h，其他值返回 400 validation。数组按 bucket 升序，sampledAt 为实际采样时间，alerts 为告警总数，onlineNodes、runningTasks、pending、failedArticles 和 queuedJobs 为同次巡检值。缺测仅有 bucket，其余值为空。规则见 [distributed.md](distributed.md)「巡检样本」。

### 持续运行接口

依据 [0034-operational-continuity.md](../20-adr/0034-operational-continuity.md)，GET /api/operations 的渠道增加 latestTaskId、latestTaskStatus、latestTaskError、latestTaskAt（最近建单时间），无任务时为空。历史产出仍由 reportTaskId 定位。retryingDetails 统计尚未到内容重试时间的失败详情，isolatedDetails 统计当前输入的存储隔离。blockedDetails 保留能力等待口径。各类等待按条件独立统计。损坏的退避时间不计入内容等待。invalidRetryDetails 统计异常条数，invalidRetrySourceId 指向其中编号最小的资源，无异常时为空，存在异常即告警。判定见 [data-model.md](data-model.md)「异常退避时间」。

按 [0036-request-and-recovery.md](../20-adr/0036-request-and-recovery.md)，渠道另返回 invalidFailureCountDetails 和 invalidFailureCountSourceId，分别为异常计数的未成功资源条数与最小资源编号，零条时编号为空。发现即告警，与时间异常分别统计，排除出正常内容退避。规则见 [data-model.md](data-model.md)「详情失败计数异常」。

按 [0035-queue-progress.md](../20-adr/0035-queue-progress.md)，运行保障增加 oldestReadyReplay。取已到执行时间的排队重放中等待最久的一项，依次按 readySince 和作业号升序。返回 id、lastId、lastProgressAt 和 readySince。按 [0036-request-and-recovery.md](../20-adr/0036-request-and-recovery.md)，等待起点取创建、最近游标推进、最近人工恢复和当前退避截止中的最晚者。人工恢复不改变游标和总排队年龄，普通更新时间不影响等待起点，推进时间未知时显示为空。没有可执行重放则对象为空。等待超过 ProcessTimeoutSeconds 时单独告警，增量心跳和其他作业的进度不抵销此信号。

顶层 hostWaits 按主机列出有效冷却或到期未确认的许可，字段为 host、cooldownUntil、reason、leaseUntil 和 reviewId。仅可人工解除时返回非空恢复编号。POST /api/host-reviews/{id}/resume 使用该 UUID，成功 204，编号无效 400 validation，许可变化、尚未到期或仍在冷却返回 409 conflict。冲突任务、主机等待与超龄待办进入巡检告警。

GET /api/operations 补充 incrementalFaults（当前增量拒写数）。各渠道增加 pendingDetails、blockedDetails、noNewData、reportTaskId 与最近有统计任务的 discovered（扫描条目）、uniqueLinks（轮内去重后链接）、listed（列表写入）、added（新增详情）、updated（覆盖详情）。统计按任务累计实际工作量，含重新派发。没有统计时报告编号为空。持续无新增按渠道计划与成功宽限计算，以最后新增为基准。异常任务告警标明编号和处置建议。

报告任务增加 unlisted（skip 受保存预算限制而未写入的新键数，排除已知键）、scanCapped（扫描达到一万条去重上限）。以最近有报告的任务倒序计算 discoveryLimitStreak，skip 新键数达到当轮保存上限即记一次，未触顶或旧报告中断连续计数，历史清理后仅统计保留部分。oldestPendingAt 为尚未成功资源的最早待办起点，含退避和能力等待，清空后为 null。未保存或扫描触顶提示立即核对，连续触顶达 FailureThreshold 时提示检查保存预算与采集间隔。触顶不等于实际丢失。

GET /api/operations 增加 detailFaults（当前详情拒写总数）和渠道最近报告的 completedPages、failedPage、listComplete。首屏失败也生成报告。completedPages 为本次派发已提交的页数，failedPage 为中断页码，listComplete 表示本次列表扫描是否按规则结束。没有页进度的任务这三项均为空。listStopReason 兼容旧报告，缺省为 null。completed 表示达到规则终点，scan_limit 表示达到扫描上限，read_error、parse_error、write_error 分别表示读取失败、解析拒绝和确认回滚的写入失败。unknown 表示写入结果未经确认，不推断失败页。新报告仅 completed 时 listComplete 为真。页数不代表已保存链接数，任务累计口径见 [distributed.md](distributed.md)「采集故障与主机冷却」。

GET /api/detail-faults 按操作编号升序返回当前版本的详情拒写，after 缺省 0，每次最多 100 条。字段为 id、sourceId、channelId、attempts、lastError、nextAttemptAt、updatedAt。nextAttemptAt 为空表示暂停。POST /api/detail-faults/{id}/resume 仅恢复当前暂停版本，成功 204，参数错误 400，过期、已恢复或未暂停返回 409。恢复后由后续采集回填，不直接触发请求。

GET /api/article-faults 按编号升序，after 为上一页末编号，缺省 0，每次最多 100 条。返回当前版本隔离记录数组，含 id、detailId、channelId、attempts、lastError、nextAttemptAt、inputTime。下次尝试为空表示暂停。POST /api/article-faults/{id}/resume 仅对当前暂停版本生效，成功 204，参数错误 400，已变化或不存在 409。

## 配置

`Admin:Monitoring` 下的 `IntervalSeconds`（默认 60）控制巡检间隔。`ProcessTimeoutSeconds`（300）判定加工心跳超时、最久排队及重放游标停滞告警，须长于加工周期。`SourceStaleHours`（24）为成功详情的宽限时间。启用的渠道在成功基准之后至少有一次计划已超过宽限才标记过期。无成功时取渠道创建与最早资源的较早时间。编辑、失败、无新增且无详情写入均不刷新基准。`BacklogThreshold`（100）触发加工待办告警。`DetailBacklogHours`（默认 24，范围 1 至 87600 小时）判定启用渠道的详情积压。最早待办达到该时长即告警，最近新增不影响判断。`FailureThreshold`（3）判定最近连续失败轮次。无节点、当前解析失败、重放故障或暂停、无活动和最近一轮放弃也提示。日志只写告警变化及恢复。

| 配置键 | 默认值 | 说明 |
| --- | --- | --- |
| `Database:ConnectionString` | 空 | PostgreSQL 连接串，部署方注入 |
| `Admin:Endpoints:BindAddress` | `127.0.0.1` | 管理端绑定地址，必须为回环 IP |
| `Admin:Endpoints:GrpcBindAddress` | 沿用回环地址 | 节点专用绑定 IP |
| `Admin:Grpc:CertificatePath`、`Admin:Grpc:CertificatePassword` | 空 | 服务端 PFX 文件与可选密码 |
| `Admin:Grpc:NodeToken` | 空 | 由部署方注入，传输规则见 [distributed.md](distributed.md)「监听端点」 |
| `Admin:Endpoints:RestPort` | `5094` | REST HTTP/1.1 端口 |
| `Admin:Endpoints:GrpcPort` | `5095` | gRPC HTTP/2 端口 |
| `Admin:Scheduler:TickSeconds` | `5` | 调度循环周期 |
| `Admin:Scheduler:MaxRuntimeSeconds` | `86400` | 新任务整轮时限，1–604800 秒 |
| `Admin:Scheduler:DefaultBatchLimit` | `1000` | 任务包默认批量上限 |
| `Admin:Reconciliation:*` | 见 `appsettings.json` | 对账、探测、重派、心跳与清理参数 |
| `Admin:Grpc:SendTimeoutSeconds` | `5` | 下行写入超时 |
| `Admin:Grpc:ProbeTimeoutSeconds` | `5` | 单次探测超时 |

全部支持 `K_SPIDER__` 前缀环境变量覆盖；优先级见 [AGENTS.md](../../AGENTS.md)。用户系统移除后无用户认证配置键（ADR 0014）。

## 测试与守门

- admin 核心测试在 `tests/k-spider-admin-tests/`：状态机、schedule 解析、同渠道互斥、任务生命周期、对账重派/
  放弃、节点选择、总览/原始数据查询映射与 DI 图解析；渠道启停命令、安全头与异常边界另有进程内真实
  HTTP 管道的行为测试（Kestrel 临时端口 + 内存仓储，离线）；用户认证测试随用户系统移除（ADR 0014）；
- v2 架构/契约守卫在 `tests/k-spider-guards/`；gRPC 消息 round-trip 在 `tests/k-spider-grpc-tests/`；
- 真实 PostgreSQL 的 repository 读写用例在 `tests/k-spider-admin-tests/Live/`，带 `TestCategory=Live`，
  需注入 `K_SPIDER_LIVE_DB` 手动执行，不进入默认门禁；
- 测试分层与门禁边界见 [testing.md](../30-guides/testing.md)。

## 待确认事项

- 生产主机与网络拓扑。进程管理见 [dev-workflow.md](../30-guides/dev-workflow.md)「Linux 托管与版本回滚」。

## 相关文档

- [system-overview.md](system-overview.md)、[distributed.md](distributed.md)、[auth.md](auth.md)、[web.md](web.md)：
  admin 的上游规则与下游调用方；
- [data-model.md](data-model.md)：业务表语义；
- [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md)、
  [0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md)：原始数据与总览端点/DTO；
- [0010-admin-modular-monolith.md](../20-adr/0010-admin-modular-monolith.md)、
  [0011-admin-data-access-linq2db.md](../20-adr/0011-admin-data-access-linq2db.md)：admin 结构与数据访问决策；
- [dev-workflow.md](../30-guides/dev-workflow.md)：启动命令、端口与前端构建；
- [roadmap.md](../00-overview/roadmap.md)：M2 / M5 里程碑。
