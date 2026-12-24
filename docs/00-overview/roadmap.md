# 路线图

> 状态：持续更新
> 最后更新：2026-12-24

路线图只保留**近期**与**已识别**的事项；远期规划除非已经写进规格文件，否则不列入。
模块落地状态以根 [README.md](../../README.md) 状态表为准；**里程碑状态是进度的唯一来源**。

本轮范围见本文「M13 · 请求保护与恢复验收」和「M14 · 过渡测试与文档治理」。实站未通过项见 [issue-tracker.md](issue-tracker.md) #26。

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

## M2 · 分布式与调度（进行中）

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
- [ ] 其他来源的通用策略与异常页面识别；
- [x] `write_mode` 三模式、双键水位写入侧、`update_time` 刷新、`KDbException` 边界；
- [x] 首个数据源的真实响应夹具、数据库回归与平台阅读联调。

## M4 · process 文章批处理（首期已完成）

设计与边界见 [process.md](../10-architecture/process.md)；首期范围见 [0010-article-batch.md](../40-specs/0010-article-batch.md)。

- [x] 确定输出表、字段、索引与增量消费规则；
- [x] 解析器/加工器注册与版本语义；
- [x] 独立批处理命令和增量消费；
- [x] 失败重试、幂等写入与重放测试。

## M5 · admin REST 与 web 首期页面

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
- [x] M7.2 试采与追新、轮次产出、异常页拦截，四站实测结果见 [testing.md](../30-guides/testing.md)「四站小批量实测」。
- [ ] M7.2 证监会要闻实站全链路通过，见 [issue-tracker.md](issue-tracker.md) #26。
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
- [ ] M13.6b 四站全部通过，受限站点继续跟踪 #26。按项目所有者决定暂缓 24 小时长测。

## M14 · 过渡测试与文档治理

- [x] M14.1 [legacy-tests.md](../30-guides/legacy-tests.md) 按数据行列出对照与保留理由，全量校验核对实际运行清单。
- [x] M14.2 确认只读归档边界，校正两类待确认索引与演练证据范围，见 [issue-tracker.md](issue-tracker.md) #1、#6、#7。

## 暂不考虑

项目级非目标（v1 兼容、采集侧深解析、预建分析层、平台特定 AI 配置）以
[vision.md](vision.md)「非目标」为准，本文不重复；这里只保留尚未进入 vision 的评估结论。

| 事项 | 不做的原因 |
| --- | --- |
| DDL 自动向下迁移 | 三份 DDL 是幂等基线；涉及数据删除的变更先确认备份与恢复方案 |
