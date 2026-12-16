# 0006. 适配器自动登记与目录

> 状态：已实现
> 最后更新：2026-12-16
> 关联 ADR：[0016-adapter-registry.md](../20-adr/0016-adapter-registry.md)

## 目标

开发人员随代码发布适配器。运营人员查看用途、参数、关联渠道和当前在线支持情况。

## 非目标

不在控制台编写、删除或上传抓取实现，不改派发规则，不虚构数据源或注册尚不能执行任务的 worker。

## 用户场景

发布前核对清单，部署时自动登记。运营人员按编码或名称查找适配器，核对对应解析器、参数说明与渠道归属，并查看哪些在线节点声明支持。

## 契约

登记条件见 [crawler.md](../10-architecture/crawler.md)，节点语义见 [distributed.md](../10-architecture/distributed.md)，只读接口见 [admin.md](../10-architecture/admin.md)，页面入口见 [web.md](../10-architecture/web.md)。

## 验收标准

- [x] 可离线列出本版本清单，拒绝重复、无效角色、缺失解析器与未知编码。
- [x] 启动和部署命令复用同步逻辑，空清单不改库，重复同步不刷新未变行，冲突整批回滚。
- [x] 兼容旧版注册，区分未报告、空清单和明确支持。重连、断开后不沿用旧能力。
- [x] 目录可按名称、编码和类型检索，查看解析器、说明、关联渠道与在线节点，并能打开渠道详情。
- [x] 渠道配置能查看选中适配器说明。加载中、空目录和失败重试均有明确反馈。

## 边界与异常

目录为空时说明如何登记。只展示声明能力，不推断采集成功或调度结果。未报告节点不计入明确支持数。

## 验收结论

2026-12-16，登记、同步、能力快照及只读页面落地。实现见 [AdapterRegistry.cs](../../src/k-spider-crawler/Adapter/AdapterRegistry.cs)、[AdapterCatalog.cs](../../src/k-spider-crawler/Repository/AdapterCatalog.cs) 与 [AdapterCatalogPage.tsx](../../web/src/pages/AdapterCatalogPage.tsx)。

- [AdapterRegistryTests.cs](../../tests/k-spider-crawler-tests/AdapterRegistryTests.cs) 覆盖校验、同步入口、首帧和应答。数据库并发、时间戳与回滚留给 [AdapterCatalogLiveTests.cs](../../tests/k-spider-crawler-tests/AdapterCatalogLiveTests.cs) 联调。
- [AdapterCatalogApiTests.cs](../../tests/k-spider-admin-tests/AdapterCatalogApiTests.cs) 覆盖在线能力与关联渠道，[adapters.spec.ts](../../web/tests/adapters.spec.ts) 使用模拟 API 验证界面。真实节点联调见 [0007-stats-channel.md](0007-stats-channel.md)。
