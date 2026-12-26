# 架构决策记录（ADR）

> 状态：已确认
> 最后更新：2026-12-26

本目录登记契约与架构决策；已确认决策的正文仍以对应权威文档为准，决策记录只写「决定了什么、为什么、
影响哪里」。本文同时是 `20-adr/` 的文件索引。

## 为什么要写 ADR

代码能说明「系统现在是什么样」，但不能说明「当时为什么这样，以及否掉了哪些选项」。
半年后的人（以及 AI）最容易犯的错误，是把已经权衡过的决策当成疏漏再改一遍。
ADR 就是为了把「权衡过程」固化下来。

## 什么时候必须写

满足以下任意一条，就**先写 ADR，再写代码**：

- 引入或移除一个框架 / 重要依赖；
- 改变层之间的依赖方向或模块边界；
- 变更对外契约的兼容性（破坏性变更）；
- 选择持久化方案、部署形态、鉴权方案、调度语义；
- 明确决定「不做某件事」（负向决策同样值得记录）。

不需要写：日常业务逻辑实现、局部重构、命名调整、样式微调、文档措辞修改。

## 规则

- 新契约或契约变更：先在「待确认」区登记，向项目所有者确认后再写决策记录并同步权威文档；
- 未确认事项不得写进代码或文档正文当作既定事实，只能以【待确认】标记或「待确认事项」章节形式存在；
- 每份决策必须有状态、日期、决策人与关联权威文档；文件命名与文档状态见 [docs/README.md](../README.md)；
- 决策与权威文档冲突时，以最新已确认决策为准，并在同一次改动中修正权威文档；
- ADR 只增不改；需要改变决策时新增一篇，并在新旧两篇中互相引用；仅允许更新状态行与索引；
- 新 ADR 正文不承载进度或待办：进度归 [roadmap.md](../00-overview/roadmap.md)，问题归 [issue-tracker.md](../00-overview/issue-tracker.md)，门禁判据归 [testing.md](../30-guides/testing.md)；模板不含待办；0004–0008 的旧待办作为历史快照，不再更新；
- 每篇必须包含「备选项」与「后果（含重新评估触发条件）」。没有备选项对比的 ADR 只是公告；
  没有重新评估条件的 ADR 会被永远遵守，哪怕当初的前提早已不成立；
- 新增 ADR 后必须更新本文底部的索引表；
- 索引表是状态的**副本**：状态列必须与正文的状态行一致；分组也必须对应（「当前生效」只能是已确认，
  「历史」只能是已取代 / 已废弃）。由 [check-doc-status.mjs](../../scripts/check-doc-status.mjs) 校验，
  冲突时改正文。

**历史说明**：0001–0003 写于 ADR 0004 之前，保留原文（包括其中的旧脚本名与旧路径），
不追溯补「决策人 / 备选项 / 后果」；0004–0008 的「待办」是旧模板的历史快照（0009 正文只点名 0005–0008；0004 同样适用），不再更新；
新 ADR 一律按本文「模板」执行，现行文档守卫见 [docs/README.md](../README.md)。

## 模板

```markdown
# NNNN 决策标题

> 状态：草案
> 最后更新：YYYY-MM-DD
> 决策人：（人或 AI 会话标识）
> 关联：权威文档链接
> 影响：受影响的服务、表、接口或脚本

## 背景

要解决什么问题，当前做法为什么不够，有哪些约束（团队规模、时间、现有技术栈）。

## 备选项

| 选项 | 优点 | 代价 |
| --- | --- | --- |
| A | | |
| B | | |

## 决策

选择 A。用一两句话说明核心理由。只写结论，不重复权威文档的完整定义。

## 后果

- 正面：
- 负面（需要接受的代价）：
- 需要同步修改的位置：
- 触发重新评估的条件：
```

## 待确认

详细描述只在对应权威文档的待确认章节/条目中维护，本表只做入口索引。
本表只索引契约 / 架构 / 跨模块设计类待确认项；指南中的流程 / 工具待确认项见
[30-guides/README.md](../30-guides/README.md)「指南待确认索引」。

| 事项 | 入口 |
| --- | --- |
| 用户系统回归形态与时间（认证/账号/权限，ADR 0014 移除后待定） | [auth.md](../10-architecture/auth.md) |
| 跨模块架构待确认入口 | [system-overview.md](../10-architecture/system-overview.md) |
| 新增专用来源的 `record_key` 格式 | [data-model.md](../10-architecture/data-model.md) |
| 文章检索索引纳入正式基线 | [data-model.md](../10-architecture/data-model.md) |
| `channel.extra` 其他键 | [crawler.md](../10-architecture/crawler.md) |
| 节点级抓取配置覆盖策略 | [crawler.md](../10-architecture/crawler.md) |
| 来源限制识别器的扩展判据 | [crawler.md](../10-architecture/crawler.md) |
| 生产环境对账参数 | [distributed.md](../10-architecture/distributed.md) |
| 认证账号 PATCH 端点拆分 | [auth.md](../10-architecture/auth.md) |
| 权限模型 | [auth.md](../10-architecture/auth.md) |
| 账号恢复方式 | [auth.md](../10-architecture/auth.md) |
| 新增专用来源的 detail 写入快照 | [data-model.md](../10-architecture/data-model.md) |
| `data_status` 是否跳过详情回填 | [data-model.md](../10-architecture/data-model.md) |
| 生产主机与网络拓扑 | [system-overview.md](../10-architecture/system-overview.md) / [admin.md](../10-architecture/admin.md) |
| 图表交互 | [web.md](../10-architecture/web.md) |
| DTO 生成 | [web.md](../10-architecture/web.md) |
| 前端 i18n | [web.md](../10-architecture/web.md) |
| 富文本 / HTML 注入策略 | [web.md](../10-architecture/web.md) |
| process 节点接入与分析查询 | [process.md](../10-architecture/process.md) / [distributed.md](../10-architecture/distributed.md) |
| `data_detail` 失败行语义 | [data-model.md](../10-architecture/data-model.md) |

## 索引

### 当前生效

| 编号 | 标题 | 状态 |
| --- | --- | --- |
| [0001-admin-central-scheduling.md](0001-admin-central-scheduling.md) | admin 中央调度 | 已确认 |
| [0003-docs-and-skill-governance.md](0003-docs-and-skill-governance.md) | 文档与技能治理 | 已确认 |
| [0004-docs-and-skill-governance-v2.md](0004-docs-and-skill-governance-v2.md) | 文档治理 v2：词表、索引与守卫拆分（顺序条款由 0007 细化） | 已确认 |
| [0005-engineering-gates-first.md](0005-engineering-gates-first.md) | 工程基座加固先于分布式实现 | 已确认 |
| [0006-frontend-static-gates.md](0006-frontend-static-gates.md) | 前端静态门禁采用 ESLint + Prettier + Vitest + 体积预算 | 已确认 |
| [0007-ci-parallel-jobs.md](0007-ci-parallel-jobs.md) | CI 按域并行，质量口径与 verify 同源 | 已确认 |
| [0008-grpc-contract-project.md](0008-grpc-contract-project.md) | gRPC 契约项目采用共享生成库 | 已确认 |
| [0009-adr-does-not-track-progress.md](0009-adr-does-not-track-progress.md) | ADR 不承载进度：移除模板待办 | 已确认 |
| [0010-admin-modular-monolith.md](0010-admin-modular-monolith.md) | admin 采用模块化单体与后台循环 | 已确认 |
| [0011-admin-data-access-linq2db.md](0011-admin-data-access-linq2db.md) | admin 数据访问采用 linq2db 与裸 SQL 组合 | 已确认 |
| [0012-web-minimal-stack-and-component-tests.md](0012-web-minimal-stack-and-component-tests.md) | web 保持 React 最小栈并采用组件级测试 | 已确认 |
| [0013-comment-consistency-check.md](0013-comment-consistency-check.md) | 注释一致性检查进入 verify 门禁 | 已确认 |
| [0014-remove-user-system-for-now.md](0014-remove-user-system-for-now.md) | 用户系统暂缓：移除 admin 用户控制 | 已确认 |
| [0015-channel-configuration-and-reading.md](0015-channel-configuration-and-reading.md) | 渠道配置维护与采集数据只读分离 | 已确认 |
| [0016-adapter-registry.md](0016-adapter-registry.md) | 适配器代码注册、自动同步与节点能力展示 | 已确认 |
| [0017-stats-channel.md](0017-stats-channel.md) | 国家统计局首条渠道与列表内回填 | 已确认 |
| [0018-channel-execution.md](0018-channel-execution.md) | 渠道采集规则、快照与按能力派发 | 已确认 |
| [0019-manual-task-retry.md](0019-manual-task-retry.md) | 失败任务手动重试 | 已确认 |
| [0020-database-clock.md](0020-database-clock.md) | 持久化任务的时间基准 | 已确认 |
| [0021-article-processing.md](0021-article-processing.md) | 独立文章加工与逐条进度 | 已确认 |
| [0022-node-transport.md](0022-node-transport.md) | 控制台回环与节点传输隔离 | 已确认 |
| [0023-schedule-v1.md](0023-schedule-v1.md) | 渠道日历调度与调度流 v1 | 已确认 |
| [0024-scheduling-recovery.md](0024-scheduling-recovery.md) | 渠道恢复与采集并发 | 已确认 |
| [0025-article-operations.md](0025-article-operations.md) | 周期加工与管理端重放 | 已确认 |
| [0026-operational-safeguards.md](0026-operational-safeguards.md) | 运行监控与服务托管 | 已确认 |
| [0027-recovery-and-observability.md](0027-recovery-and-observability.md) | 故障隔离、执行期限与结果追踪 | 已确认 |
| [0028-news-sources.md](0028-news-sources.md) | 证监会与同花顺文章渠道 | 已确认 |
| [0029-continuity.md](0029-continuity.md) | 连续采集、增量隔离和发布验证 | 已确认 |
| [0030-release-gates.md](0030-release-gates.md) | 联网审计与主分支发布演练 | 已确认 |
| [0031-discovery-queue.md](0031-discovery-queue.md) | 分离列表保存和详情回填预算 | 已确认 |
| [0032-crawl-recovery.md](0032-crawl-recovery.md) | 持续采集故障恢复 | 已确认 |
| [0033-crawl-continuity.md](0033-crawl-continuity.md) | 采集连续性与重叠建单 | 已确认 |
| [0034-operational-continuity.md](0034-operational-continuity.md) | 来源保护、任务冲突与积压治理 | 已确认 |
| [0035-queue-progress.md](0035-queue-progress.md) | 来源限制、队列推进与渠道状态 | 已确认 |
| [0036-request-and-recovery.md](0036-request-and-recovery.md) | 请求归属、局部阻塞与恢复验证 | 已确认 |
| [0037-workload-and-acceptance.md](0037-workload-and-acceptance.md) | 加工轮转、节点容量与隔离验收 | 已确认 |
| [0038-operation-preconditions.md](0038-operation-preconditions.md) | 渠道保存前置条件与重放请求去重 | 已确认 |
| [0039-retry-cooldown.md](0039-retry-cooldown.md) | 自动重派尊重列表主机冷却 | 已确认 |
| [0040-monitor-samples.md](0040-monitor-samples.md) | 运行诊断与短期采样 | 已确认 |
| [0041-web-minification.md](0041-web-minification.md) | 生产脚本压缩器选型 | 已确认 |
| [0042-schedule-wait.md](0042-schedule-wait.md) | 定时渠道的节点等待告警 | 已确认 |
| [0043-unreleased-host-retry.md](0043-unreleased-host-retry.md) | 自动重派保护未释放的过期许可 | 已确认 |
| [0044-isolated-search-index.md](0044-isolated-search-index.md) | 文章检索索引的本地隔离试验 | 已确认 |
| [0045-json-article-sources.md](0045-json-article-sources.md) | 配对采集 JSON 文章 | 已确认 |
| [0046-channel-article-quality.md](0046-channel-article-quality.md) | 分渠道文章质量快照 | 已确认 |
| [0047-publication-time.md](0047-publication-time.md) | 原文发布时间与阅读筛选 | 已确认 |
| [0048-inline-flashes.md](0048-inline-flashes.md) | 列表全文快讯与页断点 | 已确认 |

> 0004–0008 的「待办」是旧模板历史快照，不再更新；状态行已标注，进度见 [roadmap.md](../00-overview/roadmap.md)。
>
> | ADR | 当前进度 |
> | --- | --- |
> | 0004 | roadmap M1 / M2 |
> | 0005 | roadmap M1.5 / M2 |
> | 0006 | roadmap M1.5 |
> | 0007 | roadmap M1.5 |
> | 0008 | roadmap M2 |

### 历史（已取代 / 已废弃）

| ADR | 决策 | 状态 |
| --- | --- | --- |
| [0002-grpc-transport.md](0002-grpc-transport.md) | 初期端口拆分与内网明文假设 | 已取代（见 0022） |
