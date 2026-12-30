# 渠道等待与重放恢复

> 状态：已实现
> 最后更新：2026-12-30
> 关联 ADR：[0038-operation-preconditions.md](../20-adr/0038-operation-preconditions.md)、[0042-schedule-wait.md](../20-adr/0042-schedule-wait.md)、[0043-unreleased-host-retry.md](../20-adr/0043-unreleased-host-retry.md)

## 目标

让值守人员知道定时渠道为什么没有建单、其他待办是否仍在推进，以及重放回执丢失后如何核对原作业。

## 非目标

不访问生产或新闻站点，不自动接管主机许可，不延长作业保留期。

## 用户场景

渠道已到期却没有新任务。另一个渠道有资源行被占用，操作员需要能取消任务，并在解锁后核对积压。重放提交时网络中断，刷新页面后需要继续核对这次请求。

## 契约

调度与主机保护见 [distributed.md](../10-architecture/distributed.md)，领取规则见 [crawler.md](../10-architecture/crawler.md)，重放去重见 [admin.md](../10-architecture/admin.md)「文章与运行保障」。

## 验收标准

- [x] 自动调度的日志与运行保障页区分无在线节点、能力不符和容量耗尽。持续相同原因不刷屏，恢复后只建一单。
- [x] 过期许可未释放时不空重派，独立主机仍能回填，人工核对后恢复原任务。
- [x] 独立事务锁住首条待办时，后续可领取资源仍能写入，取消不等待队首解锁，解锁后原资源可补齐且原文不重复。
- [x] 同一标签页刷新或离开后返回，相同区间的重试复用请求编号，其他区间独立，成功后主动重放使用新编号。

## 边界与异常

恢复核对不得自动提交请求。无法保存请求标识时提示用户。作业已清理、浏览器会话结束或更换客户端时不能保证找回原作业。

## 验收结论

2026-12-30 恢复入口按操作对象核对，异常响应及主机许可对照见 [issue-tracker.md](../00-overview/issue-tracker.md) #89、#90。

2026-12-29 补测成功状态缺少作业编号的场景，按未收到回执处理。浏览器复现与修复见 [issue-tracker.md](../00-overview/issue-tracker.md) #81。

2026-12-25 各项独立回归见 [issue-tracker.md](../00-overview/issue-tracker.md) #69–#72。复现时百渠道两席有 98 个渠道等待却没有对应告警，过期许可下原任务由 run_failed/0 变为 pushed/1，持锁时领取在 5 秒后取消，浏览器返回原区间时请求编号变化。修复后各项断言通过。

[ScheduledLiveTests.cs](../../tests/k-spider-crawler-tests/ScheduledLiveTests.cs) 在 macOS ARM64、PostgreSQL 16.11 上复测。组合场景中人工核对前受限节点请求为零，跨管理端重启保留派发代次，核对后原任务仅重派一次。同一重放只有一个作业。自重启管理端到两渠道的原文及当前文章对账完成测得 7844 毫秒，剩余详情待办为零。样本范围和计时条件见 [testing.md](../30-guides/testing.md)「crawler PostgreSQL Live」。
