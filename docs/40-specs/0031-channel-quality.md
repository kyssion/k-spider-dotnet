# 分渠道文章质量

> 状态：已实现
> 最后更新：2026-12-26
> 关联 ADR：[0046-channel-article-quality.md](../20-adr/0046-channel-article-quality.md)

## 目标

区分原文写入、可读产出及没有产生当前正文的原因。

## 非目标

不回推首次加工时刻，不增加周期写入、报警阈值或历史趋势。

## 用户场景

值守人员从运行保障主动检查渠道，找到未形成文章的样例并核对来源。

## 契约

见 [admin.md](../10-architecture/admin.md)「分渠道文章质量」与 [web.md](../10-architecture/web.md)「文章和运行状态」。

## 验收标准

- [x] 在一个快照中核对渠道归属、计数守恒、原文变化、失败、未适配和延迟。
- [x] 无样本时比例与延迟留空，零篇可读与无详情可以区分。
- [x] 独立展示加载、失败重试、已返回的统计与样例入口。

## 边界与异常

查询失败不能展示为全零。仅以现有可见存量核对，采集与加工失败分别统计。

## 验收结论

2026-12-26，[ArticleQualityLiveTests.cs](../../tests/k-spider-admin-tests/Live/ArticleQualityLiveTests.cs) 通过隔离库接口核对四个渠道。覆盖一资源多详情、采集失败、加工失败、版本与地址变化、负时间差、零值及空样本。二十个有效的整秒样本取第十九个。两个新增来源的真实稿件见 [0030-json-articles.md](0030-json-articles.md)「验收结论」。

[operations.spec.ts](../../web/tests/operations.spec.ts) 核对主动加载、失败重试、手动刷新、缺测和窄屏原文抽屉。[real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) 在发布包演练库中核对三篇当前可读、一篇未适配、可读率 75%，并直接打开对应未适配原文。该面板没有周期扫描，统计范围限查询时仍存在的记录。
