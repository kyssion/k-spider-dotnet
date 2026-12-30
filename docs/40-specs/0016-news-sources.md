# 0016. 总会要闻和同花顺财经要闻

> 状态：已实现
> 最后更新：2026-12-24
> 关联 ADR：[0028-news-sources.md](../20-adr/0028-news-sources.md)

## 目标

操作员可在控制台分别配置两条渠道，核对原文、查看加工后的标题和正文并按原有流程重放。

## 非目标

不开放默认域名，不采集地方局、侧栏和快讯，不增加分析接口或修改已有文章格式。

## 用户场景

在有匹配能力的节点上填入采集预设，检查允许域名和批量，保存后手动试采再决定是否启用调度。

## 契约

采集范围见 [crawler.md](../10-architecture/crawler.md)「渠道采集规则」。文章结果见 [process.md](../10-architecture/process.md)。

## 验收标准

- [x] 预设选择专用列表和配套详情，保留其他扩展。缺少节点能力或域名时不能派发。
- [x] 证监会只保留要闻，验证链接回填、标题、正文与隐藏附件排除。
- [x] 同花顺两页各 25 条，GBK 和登记的转存版可取回原条目，只请求同站 HTTPS 详情。
- [x] 两个渠道在隔离库核对采集快照与原始响应，加工成功后可增量复跑和重放。

## 边界与异常

不跟随跳转或降级。列表缺少合规链接、详情没有正文和提取失败沿用各自错误路径。外站结构与连通性需单独验收。

## 验收结论

2026-12-24 使用 [TestData/README.md](../../src/k-spider-test/TestData/README.md) 登记的真实响应。证监会门户按两个要闻栏目得到 16 个不同链接，包含图片稿，保留原栏目地址。与 v1 按相邻文本中的完整日期筛选的统计范围不同。同花顺两页共 50 条，GBK 回归用已转存的列表重新编码，未取得原站当时的字节流。

[RuleTests.cs](../../tests/k-spider-crawler-tests/RuleTests.cs) 检查链接、翻页与编码，[HtmlNewsLiveTests.cs](../../tests/k-spider-crawler-tests/HtmlNewsLiveTests.cs) 通过隔离库逐字节核对列表条目和详情。[ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 核对预设、配对和保存。[ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs) 检查提取内容。自包含包增量与重放演练见 [testing.md](../30-guides/testing.md)「发布演练」。本次规格验收使用登记响应，后续实站结果见该指南「四站小批量实测」。
