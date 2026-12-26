# 数据模型（业务表）

> 状态：已确认
> 最后更新：2026-12-26

本文定义业务表语义与规则；物理结构以 [001_business_tables.sql](../../db/001_business_tables.sql)
为唯一权威（列、约束、索引、COMMENT）。系统设施表、认证表与术语见本文「相关文档」。

## 定位与职责

定义 crawler 与 process 共享的业务数据语义：哪些数据必须原样保留、哪些字段表达数据事实、执行进度放在哪里、写入与消费如何避免重复和丢数。物理列名与约束不在此重复，以 DDL 为准。

## 结构与约定

### 模型

适配器注册 + 分类 → 渠道 → 资源 → 内容：采集表与加工输出通过详情主键关联。

| 表 | 职责 |
|---|---|
| `crawler_adapter` | 适配器注册：抓取适配器目录，parser 隐式绑定 |
| `channel_category` | 渠道分类：树形归属（站点 → 模块 → 栏目） |
| `channel` | 数据渠道：一个可拉取的数据供给单元 |
| `data_source` | 资源登记：每个要抓的资源连接一行 |
| `data_detail` | 资源内容：资源产出的原始数据，source : detail = 1 : N；行存在 = 详情已抓取 |
| `processed_article` | 每条详情至多一个最近加工结果。是否匹配当前原文以 [admin.md](admin.md)「文章与运行保障」为准。保留输入更新时间、解析器编码与版本。成功行保存标题、纯文本正文和来源 URL，失败行保存失败次数、重试时间和脱敏原因。删除详情时级联移除结果 |

### 数据与执行状态分离

- 采集行只存数据语义；采集执行进度以 `exec_status` 显式表达，重试细节在 `extra` 约定键；执行引擎状态可重建、可重放；
- `data_status` 记数据事实，`exec_status` 记执行进度，两列独立；执行细节在 `extra` 约定键（`fail_count` / `next_retry_at` / `last_error`；新增约定键须先与项目所有者确认）；
- 采集表只存原始数据：解析仅限抓取必需（record_key 预映射、详情抓取目标现场解析），正文提取与解析产物归加工侧；
- 首期不分区。保留策略见本文「保留与归档」。

### record_key

统计局最新发布采用 `stats.zxfb:{channel_id}:{sha256}`。以 HTTPS 同站发布页绝对路径构成完整 URL，去除查询串和片段。对规范 URL 的 UTF-8 字节计算小写十六进制摘要。append 先在 URL 后拼换行、任务创建时间（UTC，六位小数，以 Z 结尾）、冒号和任务 ID。任务重派沿用该窗口。每个资源对应一篇稿件，详情在该资源下复用其键。规则见 [0017-stats-channel.md](../20-adr/0017-stats-channel.md)。

通用网页适配器用 web 前缀及同样的渠道与窗口算法，规范化绝对链接去掉片段、保留查询参数。配置驱动的资源在 `data_source.extra.crawl` 保存发现时的规则，其中 list_url 为该页实际地址。仅列表写入使用的 discovery_limit 保留在任务中，不写入资源的详情规则，便于旧版回填。回填沿用源行的适配器、规则和写入方式，覆盖写入同时刷新快照。见 [0018-channel-execution.md](../20-adr/0018-channel-execution.md)。

其他来源 `record_key` 格式「渠道前缀id:sha256」的精确规则【待确认】：前缀与 id 来源、hash 输入（source = 规范化链接；detail = 内容键 + 时间窗）、时间窗格式与时区；预映射与哈希由代码生成、PG 只存。

- source 键 = 资源唯一性（链接不变行不变）；
- detail 键 = 内容唯一性（可含时间窗）；
- `data_source` 不设独立 URL 列：资源定位与详情抓取目标由 raw + parser 现场解析，record_key 负责资源去重。

### 原始载荷

- raw（bytea）为未解析原始载荷，双侧留存（source 条目 / detail 全量）；
- 原文在到期后仍可访问，详见本文「保留与归档」。

### 写入规则

写入模式是渠道配置，按 source/detail 行级快照：

| 模式 | 行为 | 约束 |
|---|---|---|
| overwrite | 覆盖（upsert） | 幂等；重复执行不产生重复行 |
| skip | 不处理（DO NOTHING） | 已存在行保持不变 |
| append | 增加（直接插入） | 要求 record_key 含时间窗 |

当前详情回填沿用资源快照，配置驱动的规则见本文「record_key」。

### 水位与时间

- 按 `(update_time, id)` 稳定排序。加工消费的缺口检查与重放见 [process.md](process.md)「核心流程」。
- `update_time` 由写入方显式刷新；基线 DDL 不建触发器，overwrite / append / 状态更新都不得依赖 `DEFAULT now()` 代替更新。

### 适配器与枚举

- adapter 列语义：`adapter` = 产出本行的适配器编码快照；`detail_adapter` = 详情抓取适配器编码；两者都存编码，不建外键；
- 采集 parser 隐式绑定 adapter（驱动抓取的最小解析），不单独配置；
- 适配器目录由 `crawler_adapter` 表登记，业务表存编码，不建外键。code 全局唯一且区分大小写，同码禁止切换 source / detail 类型。名称、描述（含可选参数说明）和解析器编码由代码同步，内容改变才刷新 update_time。保留未出现在当前构建中的历史记录，在线支持按 [distributed.md](distributed.md)「节点适配器能力」单独判断；
- 枚举列为 text：稳定集合加 CHECK 约束，开放集合（适配器编码）由代码注册表校验。

### 表级约定

- 每表三件套 `id` / `create_time` / `update_time`；表列必须 `COMMENT ON`；
- `extra` 为表级扩展容器，固定列不够时启用；
- `data_detail.channel_id` 必须等于所属 `data_source.channel_id`；数据库不强制，由 repository 写入时保证；
- `data_detail` 行存在 = 详情已抓取；失败尝试只记在 `data_source.exec_status` / `extra`。若未来允许失败 detail 行，须先修改本契约与 DDL CHECK。

## 核心流程

### 列表写入

crawler 拉取列表 → parser 生成 record_key 预映射与详情目标 → repository 按渠道 write_mode 写入 `data_source`。overwrite 幂等、skip 保留旧行、append 依赖含时间窗的 record_key。

### 详情回填

按 `data_source.exec_status` 取待回填行 → detail adapter 抓取 → repository 按配置写入 `data_detail` → 行存在即详情已抓取，`exec_status` 落成功。失败时维护执行状态、重排时间和 extra，不生成失败 detail 行。

### 水位消费

写入顺序与事务提交顺序可能不同，排序键不能单独证明旧行均已消费。见本文「水位与时间」。

### 保留与归档

依据 [0026-operational-safeguards.md](../20-adr/0026-operational-safeguards.md)，当前只预览和统计，不执行归档或删除。`channel.retention_days` 为空时永久保留。资源 `create_time` 严格早于数据库当前时刻减去相应天数（每天 24 小时）才算到期。详情和加工结果按关联关系统计潜在级联影响，包含比资源更新的子记录。

## 数据与接口

- source : detail = 1 : N；detail 只能挂在存在的 source 下；
- `data_detail.channel_id` 与所属 source 一致，由 repository 保证；
- 适配器编码、parser 编码、枚举取值与 DDL 的 CHECK / COMMENT 对齐；
- 业务表是 crawler 与 process 之间的数据契约；process 不得依赖 crawler 的内部实体或实现；
- 物理结构变更必须先改 DDL 与本文，再改代码；DDL 是幂等基线，不提供自动向下迁移。

### 历史回填等待

资源首次入队和已成功资源再次覆盖时记录 pending_since。待办重复出现、中断、退避或能力不符不刷新该起点。无起点的存量待办用首次入库时间估算。失败后在 retry_queued_at 记录本次重排时间，仍须满足原退避期限。可领取行按重排时间（无则取待办起点）、编号升序，成功清空两项。列表保存、领取和回填事务仍须验证派发权。详情存储拒写使用 [distributed.md](distributed.md)「采集故障与主机冷却」中的版本隔离，不改变内容失败次数和待办起点。

data_source.extra 的 wait_host 保存需要的详情域名，空字符串表示等待适配器。该标记影响节点可领取性和建单偏好，成功或被新快照覆盖时清除。规则见 [crawler.md](crawler.md)「持续采集和回填」。

### 异常退避时间

失败资源的 extra.next_retry_at 缺省沿用立即可领取的旧约定。已提供但无法解析的日期时间单独保留，禁止按到期领取。使用 [DetailInputs.cs](../../src/DetailInputs.cs) 的统一判定，保留原始字段、失败次数和排队时间，校正后按原队列条件重新判断。

### 详情失败计数异常

按 [0036-request-and-recovery.md](../20-adr/0036-request-and-recovery.md)，未成功资源的 extra.fail_count 缺省为零，已提供时必须是可再加一的非负十进制整数（JSON 数字或数字串，最大 2147483646）。显式 null、负数、小数、非数字和过大值保留现场，排除出历史选点和详情领取。记录失败时再次检查，防止请求期间改坏计数。仅修正计数后沿用原排队起点与其他等待条件。

### 来源时间和快讯快照

按 [0047-publication-time.md](../20-adr/0047-publication-time.md)，processed_article.published_at 为可空 timestamptz，只记录成功稿件的源站时间。来源判据见 [process.md](process.md)「发布时间来源」。新增列不改变已有结果的正文版本，存量留空至显式重放或因原文变化重新加工。

按 [0048-inline-flashes.md](../20-adr/0048-inline-flashes.md)，两种快讯均以条目的规范 HTTPS 稿件链接生成既有 web 键，详情复用该键。资源和详情各保存同一条目原始字节，状态同为 success，写入方式限定 skip。fetch_url 记录实际请求的列表页，包含翻页参数，原文中的展示链接不作为请求目标。页内任一写入失败，资源、详情与页进度一起回滚。

## 配置

- `channel.retention_days`：原始载荷保留期；
- `channel.schedule`：调度参数，见 [distributed.md](distributed.md)「渠道调度」；
- `channel.extra`：渠道实例参数与适配器参数，键表见 [crawler.md](crawler.md)；
- 写入模式是渠道配置，source/detail 行级快照；快照来源见本文「写入规则」。

## 测试与守门

- DDL 必须幂等，可在干净库重复执行；
- repository 的 write_mode、双键水位、`update_time` 刷新、source/detail 一致性必须有测试；
- 表列 COMMENT、CHECK、索引与 DDL 基线必须有契约测试；
- 文档与 DDL 的引用由 verify 的文档四检查拦截，判据见 [docs/README.md](../README.md)。

## 待确认事项

| 事项 | 说明 |
|---|---|
| 新增专用来源的 `record_key` 格式 | 前缀与 id 来源、hash 输入、时间窗格式与时区 |
| 新增专用来源的 detail 写入快照 | 使用 source 行快照还是当前 channel 配置 |
| `data_status` 是否跳过详情回填 | filtered / dead / paywalled 的处理 |
| `data_detail` 失败行语义 | 当前约定失败不生成 detail 行；未来是否允许失败行需改契约与 DDL |
| 文章检索索引纳入正式基线 | 是否将 [0044-isolated-search-index.md](../20-adr/0044-isolated-search-index.md) 的扩展和两条索引纳入部署要求与业务表 DDL，如何安排既有库建索引、验收和回退。现行基线保持不变 |

## 相关文档

- [system-overview.md](system-overview.md)、[distributed.md](distributed.md)、[auth.md](auth.md)：模块边界与相邻契约；
- [crawler.md](crawler.md)、[process.md](process.md)：写入方与消费方；
- [001_business_tables.sql](../../db/001_business_tables.sql)：物理结构唯一权威；
- [glossary.md](../00-overview/glossary.md)：术语统一。
