# 文章时间与连续阅读

> 状态：已实现
> 最后更新：2026-12-31
> 关联 ADR：[0047-publication-time.md](../20-adr/0047-publication-time.md)

## 目标

按源站时间缩小结果范围，从命中语句进入全文并连续阅读。

## 非目标

不推测缺失时间，不自动重算历史，不改变检索顺序。

## 用户场景

读者按日期和关键词筛选文章，连续翻阅后可核对当前稿件原文。

## 契约

见 [admin.md](../10-architecture/admin.md)「文章阅读筛选」与 [process.md](../10-architecture/process.md)「发布时间来源」。

## 验收标准

- [x] 来源时间可追溯，缺失、异常及旧结果保留空值，显式重放可补齐。
- [x] 日期与原筛选组合生效，分页总数准确，非法范围被拒绝。
- [x] 命中上下文按纯文本显示，连续阅读保留筛选，切换文章后不串用原文。

## 边界与异常

主动跨页连续阅读时先核对目标页再切换文章。离开当前结果、历史往返或关闭窗口后，先前的请求不得改变地址、正文或错误提示。

结果随存量变化，连续阅读不提供跨请求数据库快照。

## 验收结论

[article-navigation.spec.ts](../../web/tests/article-navigation.spec.ts) 验证空结果回退、历史往返、迟到成功和失败、错页后的重新查询与原文定位。[identifiers.test.ts](../../web/src/api/identifiers.test.ts) 单独核对分页元数据与记录位置。

2026-12-26 在本机使用已登记原文及隔离 PostgreSQL 验收。

- [PublicationTests.cs](../../tests/k-spider-process-tests/PublicationTests.cs) 与 [JsonNewsTests.cs](../../tests/k-spider-process-tests/JsonNewsTests.cs) 对照七类文章的 UTC 时刻和失效时间线索。[QualityTests.cs](../../tests/k-spider-process-tests/QualityTests.cs) 覆盖旧稿保持空值、按需重放和原文不变。
- [ReadingLiveTests.cs](../../tests/k-spider-admin-tests/Live/ReadingLiveTests.cs) 在有数据的旧结构上连续执行两次基线，核对单篇和组合筛选、东八区跨日、越界页、特殊字符与片段上界。[SchemaLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchemaLiveTests.cs) 检查缺列时拒绝启动。
- [article-reading.spec.ts](../../web/tests/article-reading.spec.ts) 覆盖文本高亮、跨页重试、回退、当前原文定位与保留筛选。[real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) 在发布包演练库中限定发布日期检索证监会稿件，核对源站时间、命中片段、高亮、正文和原文。
