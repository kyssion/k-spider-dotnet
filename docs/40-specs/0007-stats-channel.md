# 0007. 国家统计局最新发布

> 状态：已实现
> 最后更新：2026-12-16
> 关联 ADR：[0017-stats-channel.md](../20-adr/0017-stats-channel.md)

## 目标

让运营人员通过平台配置首个可持续采集的来源，查看对应资源与原始发布稿。

## 非目标

不处理历史归档、附件、指标抽取和富文本渲染。

## 用户场景

运营人员从目录选取列表和详情适配器，启用渠道后从渠道详情进入资源，选择一篇原始内容阅读。

## 契约

采集与调度遵循 [crawler.md](../10-architecture/crawler.md) 和 [distributed.md](../10-architecture/distributed.md)。阅读沿用 [0002-raw-data-browser.md](0002-raw-data-browser.md)。

## 验收标准

- [x] 节点启动后两个适配器可选，在线能力可见。
- [x] 调度一轮后，重复展示的链接只形成一份资源，详情与资源正确关联。
- [x] 三种写入模式可重派，过期派发和取消不能写入，失败不产生假详情。
- [x] 从渠道进入资源与详情，能按原始内容阅读发布稿。

## 边界与异常

列表结构异常和无正文页均作为采集失败。存储故障不消耗数据重试次数。

## 验收结论

2026-12-16，浏览器在临时 PostgreSQL 上新建分类及渠道，admin 派发一轮，[CrawlerWorker.cs](../../src/k-spider-crawler/Hosting/CrawlerWorker.cs) 接单，[RoundEngine.cs](../../src/k-spider-crawler/Engine/RoundEngine.cs) 写入一份资源及对应发布页。经 [Reader.tsx](../../web/src/features/raw-data/Reader.tsx) 核对下载内容与详情接口逐字节相同。在线验证将批量限制为 1，未执行历史采集。

- [ReleaseTests.cs](../../tests/k-spider-crawler-tests/ReleaseTests.cs) 覆盖真实响应、链接限制、窗口与冷却。
- [DispatchLiveTests.cs](../../tests/k-spider-crawler-tests/DispatchLiveTests.cs)、[ListWritesLiveTests.cs](../../tests/k-spider-crawler-tests/ListWritesLiveTests.cs)、[ResourceSnapshotLiveTests.cs](../../tests/k-spider-crawler-tests/ResourceSnapshotLiveTests.cs) 以真实 PostgreSQL 和保存的响应验证派发、取消、重派、写入、失败恢复与水位。
- 实站复现见 [getting-started.md](../30-guides/getting-started.md)「采集国家统计局最新发布」。
