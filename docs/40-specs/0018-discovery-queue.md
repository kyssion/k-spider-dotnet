# 0018. 追新保存与公平回填

> 状态：已实现
> 最后更新：2026-12-24
> 关联 ADR：[0031-discovery-queue.md](../20-adr/0031-discovery-queue.md)

## 目标

操作员可先保存本轮合规新链接，在详情速率受限时持续消化积压，并判断列表保存量是否跟得上来源更新。

## 非目标

不改存量配置，不扩大域名和访问频率，不承诺捕获扫描范围以外的文章。

## 用户场景

启用追新，详情按计划分轮回填。发生持续触顶时检查保存预算和采集间隔。旧渠道重复覆盖时，已经等待的条目也能获得名额。

## 契约

规则与领取见 [crawler.md](../10-architecture/crawler.md)，监控见 [admin.md](../10-architecture/admin.md)，表单见 [web.md](../10-architecture/web.md)。

## 验收标准

- [x] 新预设、试采切换和旧表单读写符合契约，非法预算被拒绝。
- [x] 列表保存可超过详情请求数。重复、翻页、重启和积压消化后结果唯一。
- [x] 固定首条重复覆盖时旧待办优先，能力不符、退避和派发代次仍受保护。
- [x] 已知键不计遗漏，触顶与未保存分别显示，告警可恢复。监控可查最早待办时间。

## 边界与异常

只统计已扫描和已提交的工作量。超过响应限制的失败轮、未知页面和未扫描部分无法据此计算遗漏总量。

## 验收结论

2026-12-24 使用 [ExecutionContractTests.cs](../../tests/k-spider-grpc-tests/ExecutionContractTests.cs) 和 [ConfigurationApiTests.cs](../../tests/k-spider-admin-tests/ConfigurationApiTests.cs) 核对旧规则、无效输入及重派快照。[ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 覆盖新建、切换方案、编辑和保存。

[DiscoveryLiveTests.cs](../../tests/k-spider-crawler-tests/DiscoveryLiveTests.cs) 在隔离 PostgreSQL 中使用已登记的新浪两页列表验证重启后继续回填。仓储容量用例用原条目派生一万个不同键，核对扫描边界。置顶、失败重排和同轮游标分别回归，不兼容资源见 [ResourceSnapshotLiveTests.cs](../../tests/k-spider-crawler-tests/ResourceSnapshotLiveTests.cs)。[SchemaLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchemaLiveTests.cs)、[MonitorLiveTests.cs](../../tests/k-spider-admin-tests/Live/MonitorLiveTests.cs) 核对基线缺列、旧报告、退避等待和告警恢复，[operations.spec.ts](../../web/tests/operations.spec.ts) 核对可见提示。

另在隔离事务中载入 `5af8c20` 的业务基线及四种执行状态，重复执行新版基线两次。逐行比对既有列与渠道配置一致，队列索引存在。未访问新闻站点。
