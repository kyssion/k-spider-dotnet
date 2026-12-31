# 0004. 总览

> 状态：已实现
> 最后更新：2026-12-31
> 关联 ADR：[0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)（页面设计见 [web.md](../10-architecture/web.md)，管理 API 见 [admin.md](../10-architecture/admin.md)）

## 目标

让运维人员在控制台首页看到渠道、任务与节点的当前健康度，以及最近失败任务，便于快速判断是否需要处理。

## 非目标

- 不做历史趋势、同比/环比、导出或分析看板；
- 不做渠道、任务、节点的写操作；
- 不定义新的业务表或调度语义；
- 不把 `raw` 或执行详情放进总览响应。

## 用户场景

- 作为运维人员，我希望一眼看到多少渠道启用、多少任务卡在非终态；
- 作为排障人员，我希望看到最近失败任务及失败原因，快速进入任务详情；
- 作为值班人员，我希望知道节点在线数量，判断是否是集群问题。

## 契约

| 项 | 内容 |
| --- | --- |
| 涉及聚合 | `channel`、`sys_task`、`sys_node` |
| 新增/修改端点 | `GET /api/overview`；匿名可访问，只读（用户系统暂缓，ADR 0014） |
| 新增错误码 | 无新增；数据库异常 `500 database_error` |
| 前端路由 | `/` |

响应 `OverviewResponse`：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `generatedAt` | string | UTC ISO 8601，响应生成时刻 |
| `channels` | object | `total` / `active` / `paused` / `retired` |
| `tasks` | object | `total` / `byStatus`（八个任务状态计数） |
| `nodes` | object | `total` / `online` / `offline` |
| `recentFailures` | array | 最近失败任务，最多 10 条，按 `updatedAt` 倒序 |

`recentFailures[]` 字段：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `taskId` | number | 任务主键 |
| `channelId` | number | 渠道主键，来自 `task_detail.channel_id` |
| `nodeId` | string | 执行节点 uuid |
| `status` | string | `push_failed` / `run_failed` / `abandoned` |
| `failCount` | number | `extra.fail_count` |
| `lastError` | string? | `extra.last_error`，超长截断 |
| `updatedAt` | string | UTC ISO 8601 |

## 验收标准

- [x] 匿名访问 `GET /api/overview` 返回 `200 application/json`（用户系统暂缓，ADR 0014）。
- [x] 空库返回 200，渠道/任务/节点计数均为 0，`recentFailures` 为空数组。
- [x] `channels` 各状态计数之和等于渠道总数；`nodes` 在线/离线计数之和等于节点总数。
- [x] `tasks.byStatus` 覆盖八个状态，计数与 `sys_task` 当前快照一致。
- [x] `recentFailures` 最多 10 条，按 `updatedAt` 倒序，状态只包含失败/放弃类。
- [x] 响应只读，不提供任何写方法。
- [x] 前端总览页展示加载、空、错误状态，不把失败当空数据。
- [x] 任务分布按当前快照展示，图例可跳转到相应状态的任务列表；零任务时不画占比。
- [x] 节点概况区分在线数和节点总数，提供节点列表入口。展示时区切换只改变时间格式。
- [x] 点击最近失败任务的 ID 可查看详情，即使任务已移出当前筛选页；关闭详情后保留状态筛选。

## 边界与异常

- 空数据：所有计数返回 0，`recentFailures` 返回空数组。
- 大表统计：计数使用聚合查询；若性能下降，再评估物化/缓存，不在首期引入。
- 并发更新：计数是同一请求内的近似快照，不要求跨表事务一致。
- 旧任务的渠道编号或失败计数缺失、越界时，展示沿用缺失字段的零值。原任务保持不变。
- 超长错误：`lastError` 按约定截断，避免响应过大。
- 网络失败：前端统一错误态并可重试，不乐观展示不存在的计数。

## 验收结论

2026-12-16：匿名请求开发库的 `GET /api/overview` 返回 `200 application/json`，渠道、节点、任务及八种任务状态的计数均为 0，`recentFailures` 为 `[]`。

[overview.spec.ts](../../web/tests/overview.spec.ts) 覆盖加载、首次失败后重试、刷新失败保留快照、时区切换、节点概况、图例跳转及失败任务跨页定位；
`web/src/features/overview/TaskDistribution.test.tsx` 覆盖缺失快照、零计数和图例交互。浏览器核对了空库的中性底环与非空样例的分布。

2026-12-23 补验通过。[OverviewLiveTests.cs](../../tests/k-spider-admin-tests/Live/OverviewLiveTests.cs) 在独立 PostgreSQL schema 启动真实 HTTP 服务，核对 4 个渠道、3 个节点、17 个任务的状态计数和 12 个失败任务中的最新 10 条。端点只映射 GET，四种写请求均落到 API 的 404 兜底。
