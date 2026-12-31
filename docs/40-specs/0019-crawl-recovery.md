# 0019. 持续采集故障恢复

> 状态：已实现
> 最后更新：2026-12-31
> 关联 ADR：[0032-crawl-recovery.md](../20-adr/0032-crawl-recovery.md)

## 目标

让单条拒写不阻塞健康资源，列表翻页失败后保留已验证的发现结果，节点更换期间继续遵守来源等待期限。

## 非目标

不扩大访问范围，不自动跟随跳转，不改变文章加工和保留策略。

## 用户场景

操作员从运行保障定位受阻的资源，处理存储问题后恢复回填。来源暂时不可用时，可以核对已保存的页面和中断位置。更换采集节点不得缩短等待时间。

## 契约

执行规则见 [crawler.md](../10-architecture/crawler.md)「持续采集和回填」，接口见 [admin.md](../10-architecture/admin.md)「持续运行接口」，系统状态见 [distributed.md](../10-architecture/distributed.md)。

## 验收标准

- [x] 强制拒绝批首或中间一条详情，健康条目仍能提交。拒写与内容失败计数独立，原输入可恢复，旧代不能写入。
- [x] 第二页失败后首批链接仍可查。重启后即使首页滚动，原链接仍能补齐。跨页重复、限额和不同写入模式分别验证。
- [x] 两个节点访问同一主机，出现 429 后更换节点或重启均不提前发出请求。等待期间未请求资源不增加内容失败计数，其他主机可以正常推进。

## 边界与异常

用隔离 PostgreSQL、已登记响应和模拟网络状态验证。取消、丢失派发权、提交结果未知或共享状态不可读时不能推断单条内容错误。

## 验收结论

[DetailWritesLiveTests.cs](../../tests/k-spider-crawler-tests/DetailWritesLiveTests.cs) 在详情拒写后分别阻断资源归还和隔离登记，核对队列位置、内容计罚、任务统计与再次处理结果。[recovery-conflicts.spec.ts](../../web/tests/recovery-conflicts.spec.ts) 覆盖详情恢复冲突后的重读故障与新编号确认。

2026-12-24 在本机隔离 PostgreSQL 16.11 上验证，当前回归入口见 [DetailWritesLiveTests.cs](../../tests/k-spider-crawler-tests/DetailWritesLiveTests.cs)、[DiscoveryLiveTests.cs](../../tests/k-spider-crawler-tests/DiscoveryLiveTests.cs)、[HostCooldownLiveTests.cs](../../tests/k-spider-crawler-tests/HostCooldownLiveTests.cs)。使用登记的统计局和新浪响应、单行约束与模拟的 HTTP 状态，复核 [issue-tracker.md](../00-overview/issue-tracker.md) 第 30 至 32 项。使用独立网关和独立仓储连接同一临时 schema，覆盖并发占用、失联代次、相对与绝对等待期限及共享表不可用。未访问新闻站点。

[RecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/RecoveryLiveTests.cs) 通过真实管理端核对首屏失败、当前输入过滤、游标与恢复冲突。[recovery.spec.ts](../../web/tests/recovery.spec.ts) 使用离线浏览器验证页面展示、二次确认和恢复后刷新。

在隔离事务加载 `3a2ab99` 的系统基线及资源、任务样本，连续应用两次 [002_sys_tables.sql](../../db/002_sys_tables.sql)，逐行比对原有样本一致。发布演练范围见 [testing.md](../30-guides/testing.md)「发布演练」。
