# 0003. 渠道管理

> 状态：已实现
> 最后更新：2026-12-31
> 关联 ADR：[0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)（渠道语义见 [data-model.md](../10-architecture/data-model.md)，调度见 [distributed.md](../10-architecture/distributed.md)）

## 目标

让运维人员在控制台查看渠道分类、渠道与适配器配置，并通过 admin 调度接口暂停或恢复渠道。

## 非目标

以下为首期边界，后续配置维护范围见 [0005-channel-configuration.md](0005-channel-configuration.md)。

- 不做适配器编码、parser 或抓取逻辑的在线编辑；
- 不做 `channel.extra`、`channel.schedule`、`write_mode`、`retention_days` 的在线修改；
- 不做任务手动触发、取消或重派；这些属于任务控制页面；
- 不在本规格内定义 admin REST 端点、DTO、错误码与前端路由；权威见 [admin.md](../10-architecture/admin.md) 与 [web.md](../10-architecture/web.md)。

## 用户场景

- 作为运维人员，我希望按站点/栏目查看渠道清单与适配器，确认当前启用的数据源；
- 作为运维人员，我希望暂停一个异常渠道，避免继续抓取，并在修复后恢复；
- 作为排障人员，我希望看到渠道状态、保留期与调度配置，判断任务为何没有产生。

## 契约

| 项 | 内容 |
| --- | --- |
| 涉及聚合 | `channel_category` / `channel` / `sys_task` |
| 新增/修改端点 | 渠道/分类查询与暂停/恢复，见 [admin.md](../10-architecture/admin.md)「REST 端点状态」；列表参数 `page` / `pageSize` / `categoryId` / `status` |
| 新增错误码 | `not_found`(404) / `conflict`(409，退役渠道) / `unauthorized` 不再适用（用户系统移除，ADR 0014）；异常边界 `database_error` / `internal_error`(500) |
| 前端路由 | `/channels`、`/channels/:id`，见 [web.md](../10-architecture/web.md)「路由与页面」 |

## 验收标准

- [x] 控制台页面与 API 匿名可访问（用户系统暂缓，ADR 0014）；未来用户系统回归后按 auth.md 重新引入访问控制。
- [x] 列表按分类树展示站点 → 模块 → 栏目；空分类显示空态。
- [x] 渠道行显示 source_adapter、detail_adapter、write_mode、retention_days、schedule 摘要与 status。
- [x] 支持按分类与状态过滤；分页与排序稳定，参数为 `page` / `pageSize` / `categoryId` / `status`，筛选写入 URL。
- [x] 暂停需二次确认；成功后渠道状态为 `paused`，不再派发新任务；在跑任务不被隐式取消（按当前实现确认）。
- [x] 恢复成功后渠道状态为 `active`，后续轮次可以重新派发。
- [x] 暂停/恢复属于写操作，必须写应用日志（渠道、动作、时间）；用户系统暂缓期间无操作者身份（ADR 0014）。
- [x] 首期不提供 adapter 编码、write_mode、retention、schedule、extra 的在线编辑入口。
- [x] 空列表、加载中、请求失败都有明确状态。

## 边界与异常

分类筛选只用于查询时应保留完整的长整数。无效分类不能回退为全部渠道，也不能复用上一次查询的行操作。

- 空分类/空渠道：显示空态，不报错。
- 重复暂停/恢复：幂等处理，不产生重复任务或状态抖动。
- 并发修改：以调度接口的最终状态为准；冲突时给出明确错误。
- 网络失败：不得乐观更新渠道状态；以服务端返回为准。
- 渠道已退役或不存在：拒绝操作，退役返回 `409 conflict`，不存在返回 `404 not_found`（按当前实现确认）。

## 验收结论

[list-scope.spec.ts](../../web/tests/list-scope.spec.ts) 检查分类值非法时没有渠道请求和可操作的缓存行。[real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) 以超过 JS 安全范围的合法分类查询演练库，核对请求原文和空结果。

2026-12-30，详情页按渠道编号核对暂停确认的归属，回退和启停冲突后的请求对照见 [issue-tracker.md](../00-overview/issue-tracker.md) #98、#100。

2026-12-30，列表切换与历史任务回归见 [issue-tracker.md](../00-overview/issue-tracker.md) #94、#95。[configuration-reading.spec.ts](../../web/tests/configuration-reading.spec.ts) 核对编辑冲突后列表重读也失败时仍可查看草稿，取消后可重试加载。

2026-12-30 渠道详情错配与重读后建单的复测见 [issue-tracker.md](../00-overview/issue-tracker.md) #89。

2026-12-14：按所有者指令以当前实现结果正式确认本规格契约与验收，状态转为「已实现」。

- 服务端行为（离线，`tests/k-spider-admin-tests/ChannelApiTests.cs`）：暂停/恢复状态码、幂等、
  退役 409、不存在 404、暂停后调度读取不再包含该渠道；匿名访问、安全头与异常边界见
  `SecurityApiTests` / `ApiErrorBoundaryTests`。
- 页面行为（离线 E2E，[channels.spec.ts](../../web/tests/channels.spec.ts) 和 [channel-detail.spec.ts](../../web/tests/channel-detail.spec.ts)）：分类树展示与分类筛选写入 URL 并按 `categoryId`
  请求、schedule 摘要展示、列表与详情页暂停均需二次确认（确认前不发请求）、恢复直接执行；
  空/加载/错误态组件有组件测试。
- 日志条款经代码评审确认（`ChannelCommandService` 调用 `AdminLog.ChannelStatusChanged`），
  按 [testing.md](../30-guides/testing.md)「断言约定」不做日志断言。
- 本次确认的语义：暂停不隐式取消在跑任务；错误码 409/404；列表参数如上表。用户系统回归后
  需重新引入访问控制与操作者审计（ADR 0014 重新评估条件）。
- 真实数据库联调由 Live 用例手动覆盖（`web/tests/live/` 与 `tests/k-spider-admin-tests/Live/`）。
