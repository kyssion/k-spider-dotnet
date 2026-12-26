# 操作保护与定时采集恢复

> 状态：实现中
> 最后更新：2026-12-25
> 关联 ADR：[0039-retry-cooldown.md](../20-adr/0039-retry-cooldown.md)、[0038-operation-preconditions.md](../20-adr/0038-operation-preconditions.md)、[0037-workload-and-acceptance.md](../20-adr/0037-workload-and-acceptance.md)

## 目标

让值守人员能按一次提交、一次调度和一次发布追溯结果。用可重复的隔离演练测量停机影响。

## 非目标

不请求新闻外站，不接入部署库，不调整主机限制、调度流版本或认证。生产恢复目标由部署方确定。

## 用户场景

编辑期间另一窗口暂停了渠道。重放回执丢失后操作员需要安全重试。发布期间管理端或节点中断，值守人员要知道哪些内容已经保存、哪些任务还要继续。

## 契约

操作约束见 [admin.md](../10-architecture/admin.md)，任务状态与重派见 [distributed.md](../10-architecture/distributed.md)，验收边界见 [testing.md](../30-guides/testing.md)。

## 验收标准

- [x] 过期表单不能撤销暂停。相同重放意图可以核对原作业，主动再次重放不受阻。
- [x] 主机长时间不可用时，记录实际发出请求数、任务重派与恢复情况。
- [x] 两个渠道由计划触发，节点接单，列表与详情来自登记响应。重启后核对原文、文章和再次到期的任务。
- [x] 发布物可定位到源码版本和数据库基线。独立探测能识别管理端停机。备份在另一临时实例恢复后核对内容与时间。
- [x] 指定测试机切换、回退、再升级及跨机样本还原可独立复核。
- [x] 长冷却期间空重派不换代，符合条件的异域回填仍可执行，过期后原任务可继续。
- [ ] 生产恢复目标、备份处置和外部通知接收人完成验收。

## 边界与异常

测试不得绕过真实采集端的域名检查或向运行中的还原现场派单。短时测试与生产恢复承诺分开记录。

## 验收结论

2026-12-24 以 `875715b` 为基线，全量门禁通过。[real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) 复核旧窗口保存返回 409 且仍暂停，[operations.spec.ts](../../web/tests/operations.spec.ts) 复核回执丢失与主动再次提交，[ConsoleLiveTests.cs](../../tests/k-spider-admin-tests/Live/ConsoleLiveTests.cs) 覆盖并发请求与区间冲突。

[ScheduledLiveTests.cs](../../tests/k-spider-crawler-tests/ScheduledLiveTests.cs) 在 macOS ARM64、PostgreSQL 16.11 上通过。两站按计划各完成至少两轮，覆盖模式有更新，跳过模式跨节点只取一次详情。管理端和加工进程中断后重启，替换一个采集 worker，最终两个原文与两个当前版本结果一致。首次演练发现 [issue-tracker.md](../00-overview/issue-tracker.md) #66。

2026-12-25 用同一用例复测。跨过无活动超时、多个对账周期和管理端重启后，受限主机的请求数和任务重派次数均为零。仅推进隔离库中的冷却截止时间，原任务重派一次后成功。

本轮 [rehearsal.sh](../../scripts/lib/rehearsal.sh) 还复核了管理端重启后重提已完成的作业，编号、完成态和更新时间不变。独立集群阶段测得 macOS 424 毫秒、测试机 429 毫秒。样本和计时口径见 [testing.md](../30-guides/testing.md)「发布演练」，不能据此承诺生产恢复时间。

跨版本与异机结果见 [testing.md](../30-guides/testing.md)「指定 Linux 测试机」。
