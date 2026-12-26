# 功能规格

> 状态：已确认
> 最后更新：2026-12-26

本目录回答「某个功能做到什么程度算完成」。规格的写法、状态与索引以本文为准；契约与架构决策见
[20-adr/README.md](../20-adr/README.md)。

## 为什么需要规格

「做一个项目管理页面」这样的描述无法判定完成。规格把需求压缩成可执行的验收断言，让实现者在动手前
就知道边界在哪、什么时候算做完。

## 什么时候写

由改动类型决定，分类表只在 [change-protocol.md](../50-ai/change-protocol.md)「变更分类与所需产物」维护。
一句话：**用户可见行为变化要规格；纯重构、依赖升级、样式微调、文档修订不要。**

结构性变更（调度、DDL、服务分层、工程门禁）走 ADR 或待确认，不写规格；规格只用于用户可见行为。
规格状态以本文「索引」为准，用户系统暂缓的决策见 [0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)。

## 命名与状态

- 文件名：`NNNN-短横线标题.md`，序号递增，不复用；
- 状态：`草案` → `已确认` → `实现中` → `已实现` / `已取消`（完整词表见
  [docs/README.md](../README.md)「文档状态」）；
- 完成后不删除规格，在文末追加「验收结论」，写明与规格的实际差异；
- 索引表的状态列必须与正文状态行一致；状态为「已实现」的规格必须有「验收结论」。
  两者都由 [check-doc-status.mjs](../../scripts/check-doc-status.mjs) 校验；
- 新增规格后更新本文底部的索引。

## 写法约定

- 每份规格必须写目标、非目标、用户场景、契约、验收标准、边界与异常；
- 规格不重复架构/数据模型定义，只链接权威文档；
- 未确认的范围标【待确认】，并在 [20-adr/README.md](../20-adr/README.md) 的待确认清单登记；
- 验收标准必须可执行，能直接写成测试。

## 模板

```markdown
# NNNN. 功能名称

> 状态：草案
> 最后更新：YYYY-MM-DD
> 关联 ADR：（如无则写「无」）

## 目标

一句话说明这个功能解决什么问题。

## 非目标

明确列出本次不做的部分，防止范围蔓延。

## 用户场景

- 作为〈角色〉，我希望〈能力〉，以便〈价值〉。

## 契约

| 项 | 内容 |
| --- | --- |
| 涉及聚合 | |
| 新增/修改端点 | |
| 新增错误码 | |
| 前端路由 | |

## 验收标准

- [ ] 当……时，应返回 400 且 `code = validation.xxx`
- [ ] 当……时，列表应包含……且按……排序

## 边界与异常

- 空数据：
- 超长输入：
- 并发/重复提交：
- 网络失败：

## 验收结论

（实现完成后填写：日期、实际行为与规格的差异、遗留问题）
```

## 索引

| 编号 | 标题 | 状态 |
| --- | --- | --- |
| [0001-auth-login-users.md](0001-auth-login-users.md) | 登录与账号管理 | 已取消 |
| [0002-raw-data-browser.md](0002-raw-data-browser.md) | 原始数据只读浏览 | 已实现 |
| [0003-channel-management.md](0003-channel-management.md) | 渠道管理 | 已实现 |
| [0004-overview-dashboard.md](0004-overview-dashboard.md) | 总览 | 已实现 |
| [0005-channel-configuration.md](0005-channel-configuration.md) | 分类与渠道配置维护 | 已实现 |
| [0006-adapter-catalog.md](0006-adapter-catalog.md) | 适配器自动登记与目录 | 已实现 |
| [0007-stats-channel.md](0007-stats-channel.md) | 国家统计局最新发布 | 已实现 |
| [0008-channel-execution.md](0008-channel-execution.md) | 渠道采集规则配置 | 已实现 |
| [0009-task-retry.md](0009-task-retry.md) | 失败任务手动重试 | 已实现 |
| [0010-article-batch.md](0010-article-batch.md) | 文章增量加工与重放 | 已实现 |
| [0011-node-access.md](0011-node-access.md) | 远程采集节点接入 | 已实现 |
| [0012-calendar-schedule.md](0012-calendar-schedule.md) | 日历调度 | 已实现 |
| [0013-news-presets.md](0013-news-presets.md) | 财经渠道预设 | 已实现 |
| [0014-operations.md](0014-operations.md) | 从手动采集到文章运维 | 已实现 |
| [0015-recovery.md](0015-recovery.md) | 故障恢复与结果核对 | 已实现 |
| [0016-news-sources.md](0016-news-sources.md) | 总会要闻和同花顺财经要闻 | 已实现 |

| [0017-continuity.md](0017-continuity.md) | 持续采集与故障处置 | 已实现 |
| [0018-discovery-queue.md](0018-discovery-queue.md) | 追新保存与公平回填 | 已实现 |
| [0019-crawl-recovery.md](0019-crawl-recovery.md) | 持续采集故障恢复 | 已实现 |
| [0020-crawl-continuity.md](0020-crawl-continuity.md) | 采集连续性与重叠建单 | 已实现 |
| [0021-operational-continuity.md](0021-operational-continuity.md) | 持续运行与积压诊断 | 已实现 |
| [0022-queue-progress.md](0022-queue-progress.md) | 异常隔离与队列推进 | 已实现 |
| [0023-request-and-recovery.md](0023-request-and-recovery.md) | 请求保护与恢复验收 | 已实现 |
| [0024-workload.md](0024-workload.md) | 积压可见性与满载保护 | 已实现 |
| [0025-scheduled-recovery.md](0025-scheduled-recovery.md) | 操作保护与定时采集恢复 | 实现中 |
| [0026-console-triage.md](0026-console-triage.md) | 控制台运行排查 | 已实现 |
| [0027-monitoring.md](0027-monitoring.md) | 结构化告警和运行趋势 | 已实现 |
| [0028-running-recovery.md](0028-running-recovery.md) | 渠道等待与重放恢复 | 已实现 |
| [0029-article-quality.md](0029-article-quality.md) | 文章检索与正文质量 | 已实现 |
| [0030-json-articles.md](0030-json-articles.md) | JSON 文章采集与加工 | 已实现 |
| [0031-channel-quality.md](0031-channel-quality.md) | 分渠道文章质量 | 已实现 |
| [0032-article-reading.md](0032-article-reading.md) | 文章时间与连续阅读 | 已实现 |
| [0033-inline-flashes.md](0033-inline-flashes.md) | 格隆汇与同花顺快讯 | 已实现 |

新增规格后在此登记，并同步更新 [docs/README.md](../README.md) 的目录索引（如新增目录）。
