# 控制台运行排查

> 状态：已实现
> 最后更新：2026-12-25
> 关联 ADR：[0012-web-minimal-stack-and-component-tests.md](../20-adr/0012-web-minimal-stack-and-component-tests.md)

## 目标

让值守人员从异常信号找到对应的渠道、节点、任务和样例数据，不必反复抄写编号或从整页明细中逐条查找。

## 非目标

不改变告警计算、任务分配、接口、权限或保留策略。控制台不推测节点剩余容量，不自动重试、解锁或取消。

## 用户场景

值守人员发现连续失败，需要核对最近建单和历史产出。渠道缺少匹配节点时，需要定位同一节点缺少的能力，并查看该节点的任务。

## 契约

复用 [admin.md](../10-architecture/admin.md) 已有的运行保障、适配器目录和管理查询。页面状态与跳转见 [web.md](../10-architecture/web.md)「运行排查」。

## 验收标准

- [x] 按渠道名称或编号和排查范围缩小列表，先筛选再分页。作业和渠道条件互不清除，刷新、回退和无结果均可继续操作。
- [x] 渠道告警能定位当前渠道，冲突任务能逐一核对。异常样例能打开对应资源，不从任意错误文本构造链接。
- [x] 每个节点独立列出规则匹配缺口。能力上报和持久镜像分别展示，旧数据、读取失败与空列表可区分。
- [x] 从节点查任务由服务端按节点和状态分页。切换查询不展示其他节点的可操作行。任务详情可返回对应渠道的诊断。
- [x] 对运行失败的采集任务，主动按快照主机核对共享冷却和待复核许可。无匹配、旧响应缺项、查询失败不混为可派发。
- [x] 监控、作业、隔离记录能手动重读。局部失败不掩盖其他结果，窄屏保留排查入口，沿用原体积门禁。

## 边界与异常

不完整的任务包只保留可核对的信息。无效编号不得误指另一条记录。历史报告与最近任务分开显示。筛选不改变服务端汇总或已确认的恢复对象。

## 验收结论

2026-12-25 [diagnostics.spec.ts](../../web/tests/diagnostics.spec.ts) 核对跨页筛选、任务切换期间的操作隔离、按需查询和窄屏布局。[configuration-reading.spec.ts](../../web/tests/configuration-reading.spec.ts) 核对同一节点的能力差异。[ChannelDiagnostics.test.tsx](../../web/src/features/operations/ChannelDiagnostics.test.tsx) 和 [TaskHostReview.test.tsx](../../web/src/features/tasks/TaskHostReview.test.tsx) 分别覆盖输入异常和等待状态。旧版告警文案无法识别时不附加冲突任务入口。后续结构化定位见 [0027-monitoring.md](0027-monitoring.md)。
