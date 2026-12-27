# 功能与数据源清单

> 状态：持续更新
> 最后更新：2026-12-27

## 数据源清单

下表按 **v2 有采集入口且能加工成文章** 的来源列出。解析器编码来自 [ArticleInputs.cs](../../src/ArticleInputs.cs)，不同于渠道选择的列表和详情适配器编码。
统计局使用 [CrawlFields.tsx](../../web/src/features/channels/CrawlFields.tsx) 中的专用入口，其余预设见 [news-presets.json](../../web/src/features/channels/news-presets.json)。

| 来源 | 解析器 | 正文来源 | 验收范围 |
| --- | --- | --- | --- |
| 国家统计局最新发布 | `stats.zxfb` | HTML 详情 | [0007-stats-channel.md](../40-specs/0007-stats-channel.md) |
| 新浪财经滚动 | `sina.finance` | HTML 详情 | [0013-news-presets.md](../40-specs/0013-news-presets.md) |
| 每日经济新闻头条 | `nbd.news` | HTML 详情 | [0013-news-presets.md](../40-specs/0013-news-presets.md) |
| 证监会要闻 | `csrc.news` | HTML 详情 | [0016-news-sources.md](../40-specs/0016-news-sources.md)，实站限制见 [issue-tracker.md](issue-tracker.md) #26 |
| 同花顺财经要闻 | `ths.today` | HTML 详情 | [0016-news-sources.md](../40-specs/0016-news-sources.md) |
| 华尔街见闻免费文章 | `wscn.article` | JSON 详情 | [0030-json-articles.md](../40-specs/0030-json-articles.md) |
| 东方财富财经导读 | `eastmoney.news` | JSON 详情 | [0030-json-articles.md](../40-specs/0030-json-articles.md) |
| 格隆汇快讯 | `glh.live` | 列表内全文 | [0033-inline-flashes.md](../40-specs/0033-inline-flashes.md) |
| 同花顺快讯 | `ths.flash` | 列表内全文 | [0033-inline-flashes.md](../40-specs/0033-inline-flashes.md) |

登记响应能用于离线回归。实站结果见 [testing.md](../30-guides/testing.md)「四站小批量实测」，快讯覆盖限制见 [issue-tracker.md](issue-tracker.md) #76。
旧版夹具来源见 [TestData/README.md](../../src/k-spider-test/TestData/README.md)，不计入当前接入范围。

## 控制台功能

| 要做的事 | 页面 | 实现与边界 |
| --- | --- | --- |
| 查看节点能力、配置渠道和计划 | 节点、适配器、渠道 | [crawler.md](../10-architecture/crawler.md)、[distributed.md](../10-architecture/distributed.md) |
| 手动采集、取消、失败重试 | 渠道详情、任务 | [0008-channel-execution.md](../40-specs/0008-channel-execution.md)、[0009-task-retry.md](../40-specs/0009-task-retry.md) |
| 查原文、检索文章、核对加工版本 | 数据浏览、文章 | [process.md](../10-architecture/process.md)、[0032-article-reading.md](../40-specs/0032-article-reading.md) |
| 查积压、告警和趋势，跟踪重放与故障恢复 | 总览、运行保障 | [web.md](../10-architecture/web.md)「运行排查」、[admin.md](../10-architecture/admin.md)「文章与运行保障」 |

用户系统暂缓，见 [0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)。分析与生产验收安排见 [roadmap.md](roadmap.md)。
