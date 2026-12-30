# 0013. 财经渠道预设

> 状态：已实现
> 最后更新：2026-12-23
> 关联 ADR：[0018-channel-execution.md](../20-adr/0018-channel-execution.md)

## 目标

配置人员可以从新浪财经滚动、每日经济新闻头条开始，调整规则后保存。

## 非目标

不自动启用渠道或扩大节点允许域名。

## 用户场景

已有渠道保留自定义扩展。运营人员选用财经采集规则，核对节点可访问的域名后再决定是否启用。

## 契约

见 [crawler.md](../10-architecture/crawler.md)。

## 验收标准

- [x] 按预设选择配套适配器，保留渠道其他扩展，可编辑和读回。
- [x] 以登记的列表和对应详情响应核对地址、正文与原文。

## 边界与异常

缺少适配器时不可套用，域名未允许时显示无匹配节点。

## 验收结论

2026-12-23 通过。[ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 覆盖切换预设与保留扩展。[RuleTests.cs](../../tests/k-spider-crawler-tests/RuleTests.cs) 直接加载表单预设，验证同篇列表和详情。[ResourceSnapshotLiveTests.cs](../../tests/k-spider-crawler-tests/ResourceSnapshotLiveTests.cs)、[HtmlNewsLiveTests.cs](../../tests/k-spider-crawler-tests/HtmlNewsLiveTests.cs) 在独立 PostgreSQL 逐字节比对两个来源的原文。HTTP 使用 [TestData/README.md](../../src/k-spider-test/TestData/README.md) 登记的响应，本轮未访问财经实站。
