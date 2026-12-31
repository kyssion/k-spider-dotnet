# 文章检索与正文质量

> 状态：已实现
> 最后更新：2026-12-31
> 关联 ADR：[0036-request-and-recovery.md](../20-adr/0036-request-and-recovery.md)、[0044-isolated-search-index.md](../20-adr/0044-isolated-search-index.md)

## 目标

用户切换检索条件后只等待仍在查看的内容，查到的稿件可核对标题、有效段落及原始出处。

## 非目标

不改变字面检索、分页与精确总数，不部署索引，不推断或新增发布时间字段。

## 用户场景

值守人员检索常见中文词后更换筛选。查阅一篇新浪文章时，能从详情核对原文，确认推广块已排除并且末段保留。

## 契约

检索与取消见 [admin.md](../10-architecture/admin.md)「文章关键词查询」和 [web.md](../10-architecture/web.md)「文章和运行状态」。正文提取见 [process.md](../10-architecture/process.md)「结构与约定」。

## 验收标准

- [x] 切换关键词或离开列表时撤销无人使用的请求，共用查询的其他读者仍能取得结果。
- [x] 核对中文单字、双字、长词、高命中词、未命中和特殊字符的分页、排序、总数与越界页。
- [x] 按来源核对真实样本标题、首尾段落及原文中的时间依据，识别隐藏、推广与缺失正文。
- [x] 新浪历史结果可换版和重放。保留实质段落和原始响应字节，正文中的同名普通文字不被误删。

## 边界与异常

采集限制与数据库失败沿用各自的处置路径。样本集不能代表站点总体质量，源站时间线索与加工时刻分别核对。

## 验收结论

2026-12-26，本机隔离样本通过。范围限仓库登记的五个站点、六篇原文。正文覆盖统计局月度调查、证监会会见稿、同花顺政策稿、每经电池回收稿以及新浪美光和奥多比稿。时间线索分别来自前两者的 PubDate、同花顺可见时间、每经内嵌 pubDate 和新浪 article:published_time。奥多比稿的发布时间与更新时间不同，未用后者代替前者。实际时间与首末段断言只在 [QualityTests.cs](../../tests/k-spider-process-tests/QualityTests.cs) 维护。

- [queries.test.tsx](../../web/src/features/operations/queries.test.tsx) 验证共用读者和取消。[ArticleSearchLiveTests.cs](../../tests/k-spider-admin-tests/Live/ArticleSearchLiveTests.cs) 核对分页、转义和快照，并持表锁确认断开 HTTP 后数据库不再等待，下一次同词查询仍可执行。检索成本见 [measurements.md](../30-guides/measurements.md)「六篇原文检索与写入」。
- [RecoveryLiveTests.cs](../../tests/k-spider-process-tests/RecoveryLiveTests.cs) 保留版本 2 的五篇完整摘要和隐藏内容回归。新浪另核对两篇新版全文摘要、仅余推广时拒绝、保留相似类名与普通文字，以及原稿不变时的单条换版与闭区间重放。
- [CapacityResults.cs](../../tests/k-spider-crawler-tests/CapacityResults.cs) 经真实接口按渠道检索六篇，核对文章状态、资源归属、来源地址及详情原始响应，推广语匹配零篇。[real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) 在隔离演练库检索证监会稿件，打开正文、核对原文再返回。
