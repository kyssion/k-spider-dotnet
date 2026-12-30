# 格隆汇与同花顺快讯

> 状态：已实现
> 最后更新：2026-12-30
> 关联 ADR：[0048-inline-flashes.md](../20-adr/0048-inline-flashes.md)

## 目标

通过两种分页方式核对列表全文、增量去重与重放。

## 非目标

不访问外站，不扩展收费、签名接口或全量历史。

## 用户场景

操作员选用固定来源，追新后直接从文章返回登记的原始快讯。

## 契约

见 [crawler.md](../10-architecture/crawler.md)「列表全文快讯」与 [distributed.md](../10-architecture/distributed.md)「快讯任务断点」。

## 验收标准

- [x] 两组预设和节点能力匹配，真实双页原文可入库，无额外详情请求。
- [x] 重复轮不重复写入，异常页回滚，格隆汇同任务可从已提交的页续读。
- [x] 两来源可加工、检索和重放，标题缺失与错误条目按约定处理。

## 边界与异常

快讯窗口之外的漏稿不作补齐保证。站点可达性与实时字段变化另行验证。

## 验收结论

2026-12-26，以 [TestData/README.md](../../src/k-spider-test/TestData/README.md) 登记的两组双页响应验收。按时间游标登记的其他站点、需要凭据或签名的入口未纳入本轮。

- [ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 和 [AdapterCatalogApiTests.cs](../../tests/k-spider-admin-tests/AdapterCatalogApiTests.cs) 检查预设保存、错误配对、域名及能力限制。[InlineFlashTests.cs](../../tests/k-spider-crawler-tests/InlineFlashTests.cs) 覆盖短页、游标停滞、付费试读、异常业务状态、空正文及地址错配。
- [FlashRoundLiveTests.cs](../../tests/k-spider-crawler-tests/FlashRoundLiveTests.cs) 在隔离库运行完整双页，格隆汇写入 30 条，同花顺写入 100 条。两站各轮只发两次列表请求，重复轮没有新增或改写，按原文字节核对首条，并核对全量资源详情一致性、发布时间、加工、重放、检索和渠道可读数。格隆汇四条无标题稿件按导语成题。
- 第二页约束故障后仅保留首批 15 条或 50 条。格隆汇按 2694746 继续，同花顺重扫后依据稿件键补齐。完成的格隆汇任务再次重派未发请求。

2026-12-30，[SourceConsistencyLiveTests.cs](../../tests/k-spider-crawler-tests/SourceConsistencyLiveTests.cs) 在快讯派发后将渠道切换为同花顺要闻，原任务仍按冻结快照写入两页快讯。在隔离库模拟两条沿用要闻编码的旧数据，分别保留换版拒写和当前成功结果。仅改回详情编码后，管理端不再展示旧隔离，按旧编号恢复返回 409，原成功结果变为待更新。增量重算两条后改写标题再重放，除写入时间外两次结果逐字段相同。
