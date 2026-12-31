# 0009. 失败任务手动重试

> 状态：已实现
> 最后更新：2026-12-31

## 目标

运营人员排除故障后，可从失败任务发起一次执行，查看派发结果并跟踪任务进度。

## 非目标

不提供任意脚本、批量重跑或定时调度开关。

## 用户场景

从总览进入失败任务，或在任务列表中找到目标，核对失败原因和本次执行范围，确认后发起重试。

## 契约

重派范围见 [distributed.md](../10-architecture/distributed.md)「手动重试」，响应见 [admin.md](../10-architecture/admin.md)「手动重试接口」。

## 验收标准

- [x] 列表和详情可定位允许重试的任务，执行前说明本次操作的影响。
- [x] 目标渠道不可用、无匹配节点或任务已变更时，给出可读反馈。
- [x] 多次点击及与后台调度并发时，不会重复派发同一轮。
- [x] 派发结果和最终执行结果可区分，关闭详情后保留列表筛选条件。

## 边界与异常

不得把运行中、已成功、已放弃或已取消的任务当作失败任务。旧派发的迟到回报不得覆盖新的执行状态。

## 验收结论

2026-12-30，并发重派与取消的通知归属、任务筛选回退和取消冲突后的确认范围见 [issue-tracker.md](../00-overview/issue-tracker.md) #97、#99、#100。

2026-12-30 任务主键、错配详情及写入目标检查见 [issue-tracker.md](../00-overview/issue-tracker.md) #89。

2026-12-17，在独立 PostgreSQL 库中通过 Chromium 操作任务页 [TasksPage.tsx](../../web/src/pages/TasksPage.tsx)，实际运行 admin 和 crawler。统计局任务因本机 DNS 映射被拒绝而进入运行失败。在临时节点启用 [getting-started.md](../30-guides/getting-started.md) 所述的透明代理选项后，原任务重新派发并执行成功，新增一条资源和一条详情。原任务主键、创建时间、配置快照和自动重派计数保持不变，派发令牌已更新。

- [TaskRetryApiTests.cs](../../tests/k-spider-admin-tests/TaskRetryApiTests.cs) 覆盖准入、节点匹配、旧任务、下行失败和条件更新未命中时的互斥决定。节点先写执行进度时，对照原代次、另一代次和已取消任务的接口响应。
- [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 在两个重试请求均已等锁后取消调用方令牌，核对单次换代与持有者，并对照渠道暂停、任务取消和清理后的结果。
- [PostgresRepositoryLiveTests.cs](../../tests/k-spider-admin-tests/Live/PostgresRepositoryLiveTests.cs) 检查并发竞争、渠道校验与旧代次写入。
- [task-retry.spec.ts](../../web/tests/task-retry.spec.ts) 检查按钮范围、确认和筛选保留，分别核对冲突后仍然失败与推送失败后手动再试，见 [web.md](../10-architecture/web.md)「数据请求与缓存」。

与确认范围一致。
