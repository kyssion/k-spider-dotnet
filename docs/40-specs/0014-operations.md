# 0014. 从手动采集到文章运维

> 状态：已实现
> 最后更新：2026-12-23
> 关联 ADR：[0024-scheduling-recovery.md](../20-adr/0024-scheduling-recovery.md)、[0025-article-operations.md](../20-adr/0025-article-operations.md)、[0026-operational-safeguards.md](../20-adr/0026-operational-safeguards.md)

## 目标

运营人员可以发起一次采集，在自动加工后搜索和核对原文，并查看异常和保留期影响。

## 非目标

不接入外部消息平台，不删除业务数据，不迁移用户系统。

## 用户场景

渠道配置变更后手动采集验证，按标题定位文章。修正规则后重放受影响的详情区间，检查累计结果及失败原因。

## 契约

见 [admin.md](../10-architecture/admin.md)「文章与运行保障」、[process.md](../10-architecture/process.md)「周期与重放作业」。

## 验收标准

- [x] 重启与终态清理不重复触发，单节点明确失败有界重试，失联不回派。
- [x] 任务并发上限生效，等待期间能取消，手动采集不重复建单。
- [x] 工作进程自动增量加工，区间重放可跨批恢复。支持文章查询、详情及原文定位。
- [x] 展示失败、积压、告警与只读到期影响，拒绝无效参数及缺失数据库约束。

## 边界与异常

重放需显式确认。库故障不推进游标，监控查询失败不得显示为健康。外部通知与跨机实测另行验收。

## 验收结论

2026-12-23 首期通过。调度回归见 [issue-tracker.md](../00-overview/issue-tracker.md)「已处理」。[TaskRetryApiTests.cs](../../tests/k-spider-admin-tests/TaskRetryApiTests.cs) 覆盖并发建单，[DispatchLiveTests.cs](../../tests/k-spider-crawler-tests/DispatchLiveTests.cs) 验证排队取消。[ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs) 验证重放断点、故障回滚与增量隔离。

[OperationsLiveTests.cs](../../tests/k-spider-admin-tests/Live/OperationsLiveTests.cs)、[SchemaLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchemaLiveTests.cs) 在 PostgreSQL 上检查检索、预览去重、失败告警和启动约束。[operations.spec.ts](../../web/tests/operations.spec.ts) 覆盖检索、原文和重放确认。自包含包在本机连接两个节点，以 3 条已登记响应验证分批重放、告警恢复和周期进程停机。[real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) 核对真实控制台与接口。未访问外站或跨机部署。
