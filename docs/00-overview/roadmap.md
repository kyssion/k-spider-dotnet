# 路线图

> 状态：持续更新
> 最后更新：2026-12-27

本机已验收至 M21.13、M22.8 和 M23.7。下一步优先验证单日查询预留名额的利用率，再评估补读中断时的快讯覆盖和时效。
模块落地状态见根 [README.md](../../README.md)。本文按优先级安排工作，里程碑编号保留历史顺序。

## 近期优先级

| 优先级 | 里程碑 | 进入下一步的依据 |
| --- | --- | --- |
| P0 | RC 远端验收（发版前） | 核对同一提交的两项远端结果，见本文「候选版收尾」 |
| P1 | M23.8 | 依第 73 项对照固定预留和空闲时借用名额的得失，评估对后到单日查询的影响 |
| P2 | M22.9 | 依第 76 项核对补读中断和游标停滞时的额外请求、漏稿与延迟 |
| P3 | M24 | 由具体分析需求触发 |

M13.6b 按站点授权单独推进。M17 生产事项暂缓，恢复部署计划时列为上线前 P0。扩大并发检索前须复测 [issue-tracker.md](issue-tracker.md) 第 73 项。

### 候选版收尾（本机与远端分开验收）

- [x] 补齐三份 DDL 的表清单守卫，将 v1 逐例对照接入日常 CI，见 [issue-tracker.md](issue-tracker.md) #67、#68。
- [x] 在同一工作区完成全量校验、联网审计及本机隔离发布演练，候选包与验收范围见 [testing.md](../30-guides/testing.md)「发布演练」。
- [x] 本轮核对未跟踪文件和包内三份基线，功能变更后重新构建并验证最终包。记录见 [testing.md](../30-guides/testing.md)「发布演练」。
- [ ] 核对同一提交的日常 CI 与 Linux x64 演练，记录运行链接。旧提交和未提交候选版的结果仅作各自范围内的证据。

操作保护与恢复的验收范围见 [0025-scheduled-recovery.md](../40-specs/0025-scheduled-recovery.md)。生产项按本文「M17」单独收尾。

## M0 · 契约与骨架（已完成）

- [x] 业务表、系统设施表与认证表 DDL 基线（三份均幂等）；
- [x] admin / crawler / web 可运行骨架，process 目录保留；
- [x] 数据模型、分布式、认证、crawler、admin、web 设计文档；
- [x] v1 代码、部署单元与旧库导出已归档（见根 [README.md](../../README.md) 项目结构）；
- [x] v1 测试暂留作为过渡门禁（见 [testing.md](../30-guides/testing.md)「测试分层」）。

## M1 · 文档治理 v2（已完成）

- [x] 文档状态词表统一，状态块与日期机器校验；
- [x] 引用、重复、结构、状态四个守卫脚本拆分，共用 `scripts/lib/` 解析层；
- [x] 目录索引覆盖、ADR 必备章节、规格验收结论、待确认索引机器校验；
- [x] 新增问题追踪与路线图，关闭「已知问题只存在于会话」的缺口；
- [x] verify 与 CI 同源：文档检查、构建、格式、测试使用同一质量口径；CI 按域并行（[0007-ci-parallel-jobs.md](../20-adr/0007-ci-parallel-jobs.md)）。

## M1.5 · 工程基座加固（基础设施已完成）

- [x] 建立 v2 架构/契约守卫项目 `tests/k-spider-guards/`，加入 `.sln` 与门禁；
- [x] 编译门禁：`TreatWarningsAsErrors`、分析器、`EnforceCodeStyleInBuild`；
- [x] 依赖可复现：`nuget.config` 固定源、CPM 传递依赖钉版；
- [x] 前端门禁：ESLint / Prettier / Vitest / 首屏体积预算（[0006-frontend-static-gates.md](../20-adr/0006-frontend-static-gates.md)）；
- [x] `dev.sh` / `stop.sh`；
- [x] CI 依赖审计与测试报告产物；
- [x] CI 按域并行（[0007-ci-parallel-jobs.md](../20-adr/0007-ci-parallel-jobs.md)）；
- [x] 统一 `verify.sh` 的 SDK 提示与 `global.json` 口径（[issue-tracker.md](issue-tracker.md) K）。

判据与目标门禁见 [testing.md](../30-guides/testing.md)「当前门禁与目标门禁」；本里程碑只定顺序，不改变任何业务契约。
M1.5 引入的新依赖已按红线 10 登记（前端工具见 [0006-frontend-static-gates.md](../20-adr/0006-frontend-static-gates.md)）；
后续新增依赖仍先登记 ADR / 待确认。

## M2 · 分布式与调度（首期已完成）

- [x] 创建 `src/k-spider-grpc/`：proto 与生成代码，admin / crawler 共同引用（[0008-grpc-contract-project.md](../20-adr/0008-grpc-contract-project.md)）；
- [x] admin 模块化单体、任务状态机、PostgreSQL 仓储与 REST 基座（[0010-admin-modular-monolith.md](../20-adr/0010-admin-modular-monolith.md)、[0011-admin-data-access-linq2db.md](../20-adr/0011-admin-data-access-linq2db.md)）；
- [x] 冻结 v1 消息、错误码与流控，验证两节点故障切换；
- [x] 日历调度与节点传输隔离，见 [0012-calendar-schedule.md](../40-specs/0012-calendar-schedule.md) 和 [0011-node-access.md](../40-specs/0011-node-access.md)。
- [x] admin 调度循环：读 `channel.schedule` 生成任务包，按执行能力及节点负载派发（实站记录见 [0007-stats-channel.md](../40-specs/0007-stats-channel.md)）；
- [x] 扩展注册消息，按在线连接展示抓取节点能力（[0016-adapter-registry.md](../20-adr/0016-adapter-registry.md)），消息版本见 [distributed.md](../10-architecture/distributed.md)；
- [x] 节点注册、心跳、任务下发、取消、探测与终态回报；
- [x] 对账与重派：无活动超时、探测 K/T、重派上限与 `abandoned` 收敛（故障演练范围见 [issue-tracker.md](issue-tracker.md) #5）；
- [x] 任务列表和详情支持失败任务手动重试（[0009-task-retry.md](../40-specs/0009-task-retry.md)）。
- [x] 状态机、派发 token、条件更新、取消检查点测试（admin 与首个 crawler）；
- [x] v1 过渡测试保留与对照范围见 M14。

## M3 · crawler 渠道接入（进行中）

分层、适配器、反爬与数据访问见 [crawler.md](../10-architecture/crawler.md)，源清单与迁移背景见
[features.md](features.md)。首个来源见 [0017-stats-channel.md](../20-adr/0017-stats-channel.md)。

- [x] 代码注册、启动与部署同步、目录查询、长连接注册与接单；
- [x] hosting / channel / engine / adapter / parser / kernel / common / repository 分层落地；
- [x] 公开页面 HttpGateway、按主机串行、最小间隔与失败冷却；
- [x] 渠道声明式采集、快照及节点能力匹配（[0008-channel-execution.md](../40-specs/0008-channel-execution.md)）；
- [x] 财经渠道预设及真实夹具回归，见 [0013-news-presets.md](../40-specs/0013-news-presets.md)；
- [ ] 其他来源的通用策略与异常页面识别，接入验证见本文「M22」。
- [x] `write_mode` 三模式、双键水位写入侧、`update_time` 刷新、`KDbException` 边界；
- [x] 首个数据源的真实响应夹具、数据库回归与平台阅读联调。

## M4 · process 文章批处理（首期已完成）

设计与边界见 [process.md](../10-architecture/process.md)；首期范围见 [0010-article-batch.md](../40-specs/0010-article-batch.md)。

- [x] 确定输出表、字段、索引与增量消费规则；
- [x] 解析器/加工器注册与版本语义；
- [x] 独立批处理命令和增量消费；
- [x] 失败重试、幂等写入与重放测试。

## M5 · admin REST 与 web 首期页面（首期已完成）

REST/托管见 [admin.md](../10-architecture/admin.md)，页面与前端约定见 [web.md](../10-architecture/web.md)，
用户系统已暂缓移除（[0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)，0001 已取消），
总览见 [0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md)，原始数据浏览见
[0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md)，渠道管理见
[0003-channel-management.md](../40-specs/0003-channel-management.md)。

- [x] 首期页面与接口契约确认（web.md / 0002 / 0003 / 0004 / 0012；0003 于 2026-12-14 按现状补充确认）；
- [x] REST 管理 API 首期端点与 DTO（含 overview / raw-data 只读）；
- [x] 总览、渠道管理（分类树/筛选/暂停二次确认）、任务控制、节点状态页面；登录/用户管理随用户系统暂缓移除（0014）；
- [x] 原始数据只读浏览页面；
- [x] 适配器目录，见 [0006-adapter-catalog.md](../40-specs/0006-adapter-catalog.md)；
- [x] 分类和渠道配置维护，见 [0005-channel-configuration.md](../40-specs/0005-channel-configuration.md)；
- [x] 前端 API 客户端与错误态统一处理；路由守卫/CSRF 随用户系统暂缓移除（0014）；
- [x] admin 托管 `web/dist` 的同源部署链路。

## M6 · 分析与运维

阶段 1 至 3 的故障恢复与状态核对增补验收见 [0015-recovery.md](../40-specs/0015-recovery.md)。后续部署和扩展分别验收。

| 阶段 | 验收范围 | 进度 |
| --- | --- | --- |
| 1 调度可靠性 | 建单隔离、进度复核、有界对账、单节点恢复、整轮时限与节点镜像 | 已验收，回归见 [issue-tracker.md](issue-tracker.md)「已处理」 |
| 2 数据业务闭环 | 周期加工、文章检索、原文版本核对、重放隔离与断点恢复 | 已验收，见 [0014-operations.md](../40-specs/0014-operations.md) |
| 3 数据治理与运行保障 | 只读保留期预览、按周期监控、故障告警、作业追踪、[0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md) | 已验收，告警限控制台和日志 |
| 4 正式部署 | 自包含发布、systemd 托管、日志、备份恢复、回滚、跨机演练，见 [deploy/README.md](../../deploy/README.md) | macOS 与 Ubuntu ARM64 隔离演练通过，范围见 [testing.md](../30-guides/testing.md)「发布演练」。Linux x64 运行记录见 M8.1 |
| 5 数据源与分析扩展 | 来源和文章处理见 [0016-news-sources.md](../40-specs/0016-news-sources.md) | 两条来源的登记响应已验收，实站见 M7.2。按所有者决定暂缓分析接口与页面 |

## M7 · 持续运行

功能验收见 [0017-continuity.md](../40-specs/0017-continuity.md)。

- [x] M7.1 增量拒写与历史回填隔离。
- [x] M7.2 试采与追新、轮次产出、异常页拦截，四站实测结果见 [testing.md](../30-guides/testing.md)「四站小批量实测」。证监会实站验收统一跟踪 M13.6b。
- [x] M7.3 异常任务处置、数据库启动检查与业务就绪验证。
- [x] M7.4 整包清单、恢复内容核对和独立工作流，演练范围见 [testing.md](../30-guides/testing.md)「发布演练」。
- [x] M7.4 独立工作流首次 Linux x64 远端结果见 M8.1。

## M8 · 生产可靠性与采集完整性

- [x] M8.1 统一依赖与联网门禁。提交 `5af8c20` 的 [日常 CI](https://github.com/kyssion/k-spider-dotnet/actions/runs/51522453511) 和 [Linux x64 隔离演练](https://github.com/kyssion/k-spider-dotnet/actions/runs/51522453581) 均通过，范围见 [testing.md](../30-guides/testing.md)「发布演练」。
- [x] M8.2 列表保存与详情请求独立限量，按待办时间回填，积压与触顶可查。验收见 [0018-discovery-queue.md](../40-specs/0018-discovery-queue.md)。

## M9 · 持续采集故障恢复

本轮验收见 [0019-crawl-recovery.md](../40-specs/0019-crawl-recovery.md)。

- [x] M9.1 单条详情拒写隔离与恢复。
- [x] M9.2 追新分页中断恢复与历史回填。
- [x] M9.3 跨节点主机冷却与失败归因。

## M10 · 采集连续性与重叠建单

验收见 [0020-crawl-continuity.md](../40-specs/0020-crawl-continuity.md)。

- [x] M10.1 来源限制识别与等待期限。
- [x] M10.2 跨主机历史回填。
- [x] M10.3 分页完整性与失败位置。
- [x] M10.4 同库管理端建单互斥。

## M11 · 持续运行与积压诊断

验收见 [0021-operational-continuity.md](../40-specs/0021-operational-continuity.md)。

- [x] M11.1 主机许可异常保护与人工恢复。
- [x] M11.2 冲突任务的自动重派互斥。
- [x] M11.3 加工公平分配与并发失败计数。
- [x] M11.4 最近尝试、积压告警与运行保障页面。

## M12 · 异常隔离与队列推进

验收见 [0022-queue-progress.md](../40-specs/0022-queue-progress.md)。

- [x] M12.1 来源限制识别与原文保护。
- [x] M12.2 重放等锁、退避与进度巡检。
- [x] M12.3 历史待办异常隔离与公平选点。
- [x] M12.4 渠道状态与自动重派。

## M13 · 请求保护与恢复验收

验收见 [0023-request-and-recovery.md](../40-specs/0023-request-and-recovery.md)。

- [x] M13.1 请求归属与来源等待期限。
- [x] M13.2 异常计数与文章结果锁隔离。
- [x] M13.3 人工恢复与还原副本验收。
- [x] M13.4 可见正文与版本重算。

后续验收见 [0024-workload.md](../40-specs/0024-workload.md)。

- [x] 发布补验。指定 Linux 主机复现、修正、负例和恢复验证。
- [x] M13.5a 加工轮转与锁隔离。
- [x] M13.5b 积压、进度与告警身份。
- [x] M13.5c 空转、检索和前端全包预算。
- [x] M13.6a 节点容量与忙主机让行。
- [x] M13.6b 短时隔离演练、跨版本切换和容量复核。
- [ ] M13.6b 四站全部通过。受限站点按 [issue-tracker.md](issue-tracker.md) #26 核实授权与入口后再按站复测，见 [testing.md](../30-guides/testing.md)「四站小批量实测」。按项目所有者决定暂缓 24 小时长测。

## M14 · 过渡测试与文档治理

- [x] M14.1 [legacy-tests.md](../30-guides/legacy-tests.md) 按数据行列出对照与保留理由，全量校验核对实际运行清单。
- [x] M14.2 确认只读归档边界，校正两类待确认索引与演练证据范围，见 [issue-tracker.md](issue-tracker.md) #1、#6、#7。

## M15 · 操作安全与异常收敛（已完成）

- [x] M15.1 变更前全量门禁，见本轮规格的验收结论。
- [x] M15.2 渠道编辑冲突与暂停保护。
- [x] M15.3a 长冷却下核对实际请求和自动重派，发现项见 [issue-tracker.md](issue-tracker.md) #66。
- [x] M15.3b 按 [0039-retry-cooldown.md](../20-adr/0039-retry-cooldown.md) 修复 #66 并复测。
- [x] M15.4 重放提交回执丢失后的安全重试。
- [x] M15.5 首期状态和实站跟踪入口核对。

## M16 · 定时采集全链路验收

- [x] M16.1–2 隔离环境多渠道、多节点、多轮自动调度。
- [x] M16.3–4 中断恢复、去重、原文和文章对账。
- [x] M16.5 固化本机发布演练与结果。

## M17 · 正式部署与灾难恢复

- [x] M17.1 指定非生产主机及隔离边界，见 [testing.md](../30-guides/testing.md)「指定 Linux 测试机」。
- [ ] M17.2 部署方确认生产环境及恢复目标，见 [dev-workflow.md](../30-guides/dev-workflow.md)「生产环境待确认清单」A–D。
- [x] M17.3 隔离演练中验证独立实例恢复、旧实例停写和在途任务阻断。
- [x] M17.4a 独立探测管理端停止和恢复，核对演练端接收的信号。
- [ ] M17.4b 按清单 E 验证故障和恢复两次通知，保留送达与值守确认记录。
- [x] M17.5 发布版本、基线与验证记录关联。
- [x] M17.6 测试机升级、回退、再升级与异机夹具恢复。
- [ ] M17.7 按获准范围完成生产恢复演练，留存实测损失窗口、恢复耗时与业务核对结果，逐项对照 M17.2 的目标。

## M19 · 管理后台与诊断完善

- [x] M19.1 提前优化前端全包体积，保持原有预算、样式覆盖和各页面行为，见 [web.md](../10-architecture/web.md)。
- [x] M19.2 运行告警定位、渠道诊断和受影响数据核对，见 [0026-console-triage.md](../40-specs/0026-console-triage.md)。
- [x] M19.3 节点能力核对、渠道匹配原因与节点任务追踪。
- [x] M19.4 失败任务的主机等待核对、跨页排查、独立刷新、失效状态和窄屏回归。
- [x] M19.5 结构化告警与对象定位，见 [0027-monitoring.md](../40-specs/0027-monitoring.md)。
- [x] M19.6 巡检采样与历史趋势。
- [x] M19.7 在线采集节点负载诊断。
- [x] M19.8 复核各路由开销与前端体积。

## M20 · 持续运行与故障隔离（已完成）

隔离验收见 [0028-running-recovery.md](../40-specs/0028-running-recovery.md)。涉及调度或公共接口变化时按 [change-protocol.md](../50-ai/change-protocol.md)「契约变更的强制顺序」另行确认。

- [x] M20.1 定时渠道未建单的诊断与恢复。
- [x] M20.2 过期许可保护与跨主机回填。
- [x] M20.3 队首行锁隔离、取消和补偿。
- [x] M20.4 同标签页重放回执恢复。
- [x] M20.5 多节点故障组合演练与数据对账。

## M21 · 容量与数据保留（本轮已完成）

隔离复测入口和数据见 [testing.md](../30-guides/testing.md)「混合负载」。沿用现有加工和保留规则，未调整部署参数。

- [x] M21.1 接续 [0024-workload.md](../40-specs/0024-workload.md)，分档测量混合追新、回填、重放、检索与巡检。
- [x] M21.2 复测积压持续增长的区间，区分持续写入下追平和停写后清空。
- [x] M21.3 在同等负载下对照加工批量，检查检索、巡检延迟及空间增长。
- [x] M21.4 只读核对到期资源与关联详情、文章。
- [x] M21.5 核对带载恢复和事务时长，见 [testing.md](../30-guides/testing.md)「真实原文批量对照」。
- [x] M21.6 优化加工候选、心跳复核与运行保障，见 [testing.md](../30-guides/testing.md)「大库查询对照」。
- [x] M21.7 定位并优化长文解析，以批量 150 复测积压、带载追平和事务耗时，见 [testing.md](../30-guides/testing.md)「长文分段与多来源混跑」。
- [x] M21.8 延长观察窗口，复测大库积压与追平，优化事务与心跳延迟，核对不同待办与到期占比的临时写入，见 [testing.md](../30-guides/testing.md)「大库混跑与心跳延迟」。
- [x] M21.9 复现并发检索超时，合并重复查询，降低运行保障临时写入，完成两轮长窗口对照，见 [testing.md](../30-guides/testing.md)「并发检索与运行保障临时写入」。
- [x] M21.10 在本地隔离库对照双 GIN 的并发检索、排队、空间、写入和带载恢复，见 [testing.md](../30-guides/testing.md)「隔离库文章检索索引对照」。
- [x] M21.11 核对中文短词、高命中词和长词的字面检索、写入、WAL 与长窗口追平，见 [testing.md](../30-guides/testing.md)「六篇原文检索与写入」。不同词并发超时仍见 [issue-tracker.md](issue-tracker.md) 第 73 项。正式索引见 [data-model.md](../10-architecture/data-model.md)「待确认事项」。
- [x] M21.12 核对低速、临界、停机下的积压、重放、延迟与恢复，见 [testing.md](../30-guides/testing.md)「部署模板与快速轮询」。
- [x] M21.13 按来源核对存储、维护、保留期预测和还原，见 [testing.md](../30-guides/testing.md)「按来源的存储与恢复」。

按 [data-model.md](../10-architecture/data-model.md)「保留与归档」继续只做预览，实际归档或删除须另行确认并验证可恢复性。

## M22 · 来源扩展（进行中）

- [x] M22.1 华尔街见闻免费文章通过夹具验收，见 [0030-json-articles.md](../40-specs/0030-json-articles.md)「验收结论」。
- [x] M22.2 东方财富财经导读复用同一管线，见 [0030-json-articles.md](../40-specs/0030-json-articles.md)「验收结论」。
- [x] M22.3 格隆汇快讯按整页提交，核对断点恢复和重复轮，见 [0033-inline-flashes.md](../40-specs/0033-inline-flashes.md)「验收结论」。
- [x] M22.4 同花顺快讯接入并对照页码重扫，见 [0033-inline-flashes.md](../40-specs/0033-inline-flashes.md)「验收结论」。
- [x] M22.5 逐稿核对滚动、页间插入、停采和重派的缺口与补齐范围，见 [testing.md](../30-guides/testing.md)「快讯窗口覆盖」。
- [x] M22.6 核对相邻窗口重叠、任务计数的误报、漏报及不可区分的情形，见 [testing.md](../30-guides/testing.md)「快讯缺口的可辨识性」。
- [x] M22.7 对照两站各三档轮询间隔及中断重派，逐稿核对入库延迟、缺口和请求次数，见 [testing.md](../30-guides/testing.md)「快讯轮询间隔与重派成本」。
- [x] M22.8 离线对照不同发稿批量与轮询起点，逐键核对格隆汇额外页数和固定预算下的缺口，见 [testing.md](../30-guides/testing.md)「格隆汇补读预算」。
- [ ] M22.9 仅在离线模型中加入翻页中断、旧键不可见及游标不前进，比较按预算停止与下轮续读的请求开销、漏稿和首次可见延迟。调整实际调度、增加告警、扩大采集窗口或改变断点语义前另行确认。

## M23 · 文章质量与阅读（进行中）

- [x] M23.1 建立按来源的文章质量基线并核对检索、阅读、换版与追溯，见 [0029-article-quality.md](../40-specs/0029-article-quality.md)「验收结论」。
- [x] M23.2 按渠道核对可读产出与未读原因，见 [0031-channel-quality.md](../40-specs/0031-channel-quality.md)「验收结论」。
- [x] M23.3 支持发布时间、日期范围、命中上下文与连续阅读，见 [0032-article-reading.md](../40-specs/0032-article-reading.md)「验收结论」。
- [x] M23.4 完成日期选择率、并发、取消和旧稿补齐对照，调整时间参数后复测，见 [testing.md](../30-guides/testing.md)「日期筛选与并发取消」。
- [x] M23.5 比较短词计划并优化查询，分档复测宽日期、不限日期与加工写入下的等待、取消和恢复，见 [testing.md](../30-guides/testing.md)「宽范围检索与加工写入」。
- [x] M23.6 在隔离客户端对照直接发送、共享与预留名额，核对突发和持续到达下的按期完成、取消、短查询等待及加工进度，见 [testing.md](../30-guides/testing.md)「检索排队和请求期限」。
- [x] M23.7 对照多客户端独立、共享和按日期预留名额，按端核对完成数、等待、空闲和取消后排空，见 [testing.md](../30-guides/testing.md)「多客户端检索与日期预留」。
- [ ] M23.8 仅在隔离客户端模拟暂借空闲的单日名额，比较单日查询稀疏、突发和后到时的最长等待、宽日期完成数及取消后的名额归还。正式索引见 [data-model.md](../10-architecture/data-model.md)「待确认事项」。

## M24 · 分析（暂缓）

沿用 M6 阶段 5 的决定。待有明确的分析问题、数据口径与使用者后再评估立项。

## 暂不考虑

项目级非目标（v1 兼容、采集侧深解析、预建分析层、平台特定 AI 配置）以
[vision.md](vision.md)「非目标」为准，本文不重复；这里只保留尚未进入 vision 的评估结论。

| 事项 | 不做的原因 |
| --- | --- |
| DDL 自动向下迁移 | 三份 DDL 是幂等基线；涉及数据删除的变更先确认备份与恢复方案 |
