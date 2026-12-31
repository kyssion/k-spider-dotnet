# 0017. 持续采集与故障处置

> 状态：已实现
> 最后更新：2026-12-31
> 关联 ADR：[0029-continuity.md](../20-adr/0029-continuity.md)

## 目标

健康输入持续推进，操作员能够看清实际产出并处置受阻工作。

## 非目标

不改变已有渠道，不扩大访问范围，不修改保留策略，不引入分析页面。

## 用户场景

先试采后选择追新。在运行保障核对实际新增、待回填、故障输入和异常任务编号。排障后恢复对应版本。

## 契约

见 [process.md](../10-architecture/process.md)、[crawler.md](../10-architecture/crawler.md)、[distributed.md](../10-architecture/distributed.md) 和 [admin.md](../10-architecture/admin.md)。

## 验收标准

- [x] 单批多条拒写时健康行提交，重启保留退避，暂停、换版和人工恢复互不混淆。
- [x] 批量为一时绕过不兼容旧资源，兼容节点可补齐。连续多轮区分重复、更新和新增。
- [x] 表单区分试采与追新，运行保障展示统计、无新增提示、隔离与恢复操作。
- [x] 异常包按可核对性收敛或提示人工处置，结构漂移阻止启动。

## 边界与异常

数据库不可用和取消不登记为内容故障。真实站点与发布环境另按 [testing.md](../30-guides/testing.md) 验证。

## 验收结论

2026-12-24 在 PostgreSQL 隔离库用 [ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs) 验证拒写隔离和版本切换，[ResourceSnapshotLiveTests.cs](../../tests/k-spider-crawler-tests/ResourceSnapshotLiveTests.cs)、[HtmlNewsLiveTests.cs](../../tests/k-spider-crawler-tests/HtmlNewsLiveTests.cs) 验证跨来源待办、单条批量和重复轮次，[RuleTests.cs](../../tests/k-spider-crawler-tests/RuleTests.cs) 验证异常响应拦截。

[ReconciliationServiceTests.Ownership.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Ownership.cs) 核对残缺代次和到期边界，[SchemaLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchemaLiveTests.cs)、[RecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/RecoveryLiveTests.cs) 核对结构漂移、选点、告警和恢复冲突。[ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 与 [recovery.spec.ts](../../web/tests/recovery.spec.ts) 分别覆盖表单及操作路径。来源可达性和平台覆盖按 [roadmap.md](../00-overview/roadmap.md) 单独跟踪。
