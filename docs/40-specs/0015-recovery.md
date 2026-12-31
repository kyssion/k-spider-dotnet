# 0015. 故障恢复与结果核对

> 状态：已实现
> 最后更新：2026-12-31
> 关联 ADR：[0027-recovery-and-observability.md](../20-adr/0027-recovery-and-observability.md)

## 目标

一个渠道或重放失败时其他工作仍可继续。操作员能够判断采集是否有产出、结果是否过期、哪项工作需要介入。

## 非目标

保留原文和文章，沿用当前节点协议与部署边界，外部通知和跨机部署单独验收。

## 用户场景

操作员从告警定位失去执行者的任务，复核终态后重新建单。原文变更后按编号提交重放，依照故障原因排障并继续原作业。

## 契约

见 [distributed.md](../10-architecture/distributed.md)「对账」、[process.md](../10-architecture/process.md)「周期与重放作业」、[admin.md](../10-architecture/admin.md)「文章与运行保障」。

## 验收标准

- [x] 首渠道拒写时后续两条各派发一次，丢失提交应答后复核进度和互斥。
- [x] 同页多任务并行探测且可取消，区分超时与否认持有，超期或无人持有后旧代次不能写回。
- [x] 首重放存储失败时后续作业与增量有进展，能退避、暂停、恢复，原子提交计数和游标。
- [x] 修改配置与失败重试不刷新成功时间，低频规则未到期时不误报。区别旧结果、缺少解析器、空范围与跳过。
- [x] 超过一百条增量后仍可定位保留的重放，界面可追踪与恢复。缺列时启动检查失败。

## 边界与异常

整库断连和主动取消不能当作文章提取失败。旧接口继续可用，非法筛选与重复恢复须明确拒绝。

## 验收结论

[recovery-conflicts.spec.ts](../../web/tests/recovery-conflicts.spec.ts) 核对恢复期间的轮询换版、原快照重现、自动重试、冲突、记录消失、回执中断、历史导航及增量隔离重读失败。与 [identifiers.test.ts](../../web/src/api/identifiers.test.ts) 一起覆盖混合安全与超界作业的原始 JSON，校验续读位置和恢复请求次数。[RecoveryFailureLiveTests.cs](../../tests/k-spider-process-tests/RecoveryFailureLiveTests.cs) 用不同的数据库错误区分文章拒写与恢复登记失败，核对重试前后的计数和游标。事务边界见 [system-overview.md](../10-architecture/system-overview.md)「事务故障」。

2026-12-24 在本机回环与独立 PostgreSQL 16.11 验收。调度与加工回归对应 [issue-tracker.md](../00-overview/issue-tracker.md)「已处理」13–15。两渠道触发器都拒绝写入时各进入建单四次，没有向外站派发。默认探测参数、扫描节拍一秒、同一在线节点明确否认的 101 条任务分两页终结。本机首批约 21 秒，第二批累计约 41 秒，不作为跨机时延承诺。

[SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 验证低频规则，[OperationsLiveTests.cs](../../tests/k-spider-admin-tests/Live/OperationsLiveTests.cs) 核对历史文章。[ReplayLiveTests.cs](../../tests/k-spider-admin-tests/Live/ReplayLiveTests.cs) 验证百条增量后的作业检索和并发恢复，整轮截止与缺列拒启分别见 [ReconciliationLiveTests.cs](../../tests/k-spider-admin-tests/Live/ReconciliationLiveTests.cs)、[SchemaLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchemaLiveTests.cs)。[NodeRecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/NodeRecoveryLiveTests.cs) 区分否认和超时，[DispatchLiveTests.cs](../../tests/k-spider-crawler-tests/DispatchLiveTests.cs) 检查过期接单、写入与断连时的请求取消。[recovery.spec.ts](../../web/tests/recovery.spec.ts)、[article-reading.spec.ts](../../web/tests/article-reading.spec.ts) 核对筛选、提交后定位、恢复确认和历史正文提示。

另在写入详情 2 时中断周期进程，重启后保留详情 1 的已提交进度，模拟连续五次拒写并通过 HTTP 恢复。数据库停机再上线后，同一作业完成三条且累计成功三条。浏览器连接真实管理端复核 [real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts)，另在 1360 和 375 像素宽度检查暂停状态，在窄屏恢复旧作业并提交新重放，周期进程完成两条作业。没有访问外部采集来源，未验证生产负载。
