# 路线图

> 状态：持续更新
> 最后更新：2026-12-17

路线图只保留**近期**与**已识别**的事项；远期规划除非已经写进规格文件，否则不列入。
模块落地状态以根 [README.md](../../README.md) 状态表为准；**里程碑勾选状态是进度的唯一来源**。

当前阶段：M1.5 基础设施已完成，M2 契约收尾与 M3 首条渠道并行推进。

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

v2 的契约与文档已经先行，代码侧仍以骨架为主（状态见根 [README.md](../../README.md) 状态表）：
基础设施已完成；admin 核心测试已落地，crawler/process 服务测试与 v1 过渡测试替换归 M3/M4，见 [issue-tracker.md](issue-tracker.md) #1。
v2 架构/契约守卫、编译与依赖门禁、`dev.sh` / `stop.sh`、前端静态门禁、CI 依赖审计/测试报告与按域并行均已落地。决策见
[0005-engineering-gates-first.md](../20-adr/0005-engineering-gates-first.md) 与
[0006-frontend-static-gates.md](../20-adr/0006-frontend-static-gates.md)。

- [x] 建立 v2 架构/契约守卫项目 `tests/k-spider-guards/`，加入 `.sln` 与门禁；
- [x] 编译门禁：`TreatWarningsAsErrors`、分析器、`EnforceCodeStyleInBuild`；
- [x] 依赖可复现：`nuget.config` 固定源、CPM 传递依赖钉版；
- [x] 前端门禁：ESLint / Prettier / Vitest / 首屏体积预算（[0006-frontend-static-gates.md](../20-adr/0006-frontend-static-gates.md)）；
- [x] `dev.sh` / `stop.sh`；
- [x] CI 依赖审计与测试报告产物；
- [x] CI 按域并行（[0007-ci-parallel-jobs.md](../20-adr/0007-ci-parallel-jobs.md)）；
- [x] 统一 `verify.sh` 的 SDK 提示与 `global.json` 口径（[issue-tracker.md](issue-tracker.md) K）。

判据与目标门禁见 [testing.md](../30-guides/testing.md)「当前门禁与目标门禁」；本里程碑只定顺序，不改变任何业务契约。
admin 核心测试已随 M2 落地；crawler/process 服务测试与 v1 替换见 M2 最后一项与 [issue-tracker.md](issue-tracker.md) #1。
M1.5 引入的新依赖已按红线 10 登记（前端工具见 [0006-frontend-static-gates.md](../20-adr/0006-frontend-static-gates.md)）；
后续新增依赖仍先登记 ADR / 待确认。

## M2 · 分布式与调度（进行中）

- [x] 创建 `src/k-spider-grpc/`：proto 草案与生成代码，admin / crawler 共同引用（[0008-grpc-contract-project.md](../20-adr/0008-grpc-contract-project.md)）；
- [x] admin 模块化单体、任务状态机、PostgreSQL 仓储、认证与 REST 基座（[0010-admin-modular-monolith.md](../20-adr/0010-admin-modular-monolith.md)、[0011-admin-data-access-linq2db.md](../20-adr/0011-admin-data-access-linq2db.md)）；
- [ ] 确认 proto 字段、错误码与流控（草案见 `src/k-spider-grpc/Protos/scheduler.proto`）；
- [x] admin 调度循环：读 `channel.schedule` 生成任务包，按执行能力及节点负载派发（实站记录见 [0007-stats-channel.md](../40-specs/0007-stats-channel.md)）；
- [x] 扩展注册消息，按在线连接展示抓取节点能力（[0016-adapter-registry.md](../20-adr/0016-adapter-registry.md)），其余消息字段仍待确认；
- [x] 节点注册、心跳、任务下发、取消、探测与终态回报（采集节点已接入，探测超时场景仍需故障演练）；
- [x] 对账与重派：无活动超时、探测 K/T、重派上限与 `abandoned` 收敛（admin 侧已实现，待联调）；
- [x] 任务列表和详情支持失败任务手动重试（[0009-task-retry.md](../40-specs/0009-task-retry.md)）。
- [x] 状态机、派发 token、条件更新、取消检查点测试（admin 与首个 crawler）；
- [ ] v1 过渡测试替换（crawler/process 服务测试稳定后；[issue-tracker.md](issue-tracker.md) #1）。

## M3 · crawler 首个适配器（进行中）

分层、适配器、反爬与数据访问见 [crawler.md](../10-architecture/crawler.md)，源清单与迁移背景见
[features.md](features.md)。首个来源见 [0017-stats-channel.md](../20-adr/0017-stats-channel.md)。

- [x] 代码注册、启动与部署同步、目录查询、长连接注册与接单；
- [x] hosting / channel / engine / adapter / parser / kernel / common / repository 分层落地；
- [x] 公开页面 HttpGateway、按主机串行、最小间隔与失败冷却；
- [x] 渠道声明式采集、快照及节点能力匹配（[0008-channel-execution.md](../40-specs/0008-channel-execution.md)）；
- [ ] 其他来源的通用策略与异常页面识别；
- [x] `write_mode` 三模式、双键水位写入侧、`update_time` 刷新、`KDbException` 边界；
- [x] 首个数据源的真实响应夹具、数据库回归与平台阅读联调。

## M4 · process 结构化契约

设计与边界见 [process.md](../10-architecture/process.md)；输出契约仍在待确认事项中。

- [ ] 确定输出表、字段、索引与增量消费规则；
- [ ] 解析器/加工器注册与版本语义；
- [ ] 以 `node_type='process'` 接入节点与任务机制；
- [ ] 失败重试、幂等写入与重放测试。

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

部署单元见 [deploy/README.md](../../deploy/README.md)；分析层不预建，见本文「暂不考虑」。
可观测性与告警设计待补。

- [ ] 语义层、查询引擎与物化/派生表（按真实需求立项）；
- [ ] 健康探测、告警通道与规则注册；
- [ ] 自包含发布、systemd 托管、日志与回滚方案。

## 暂不考虑

项目级非目标（v1 兼容、采集侧深解析、预建分析层、平台特定 AI 配置）以
[vision.md](vision.md)「非目标」为准，本文不重复；这里只保留尚未进入 vision 的评估结论。

| 事项 | 不做的原因 |
| --- | --- |
| DDL 自动向下迁移 | 三份 DDL 是幂等基线；涉及数据删除的变更先确认备份与恢复方案 |
