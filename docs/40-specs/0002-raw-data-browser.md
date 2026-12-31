# 0002. 原始数据只读浏览

> 状态：已实现
> 最后更新：2026-12-31
> 关联 ADR：[0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)（数据契约见 [data-model.md](../10-architecture/data-model.md)，页面与接口边界见 [web.md](../10-architecture/web.md) 与 [admin.md](../10-architecture/admin.md)）

## 目标

让运维人员在控制台按渠道、时间与执行状态浏览 crawler 留存的原始载荷和详情，用于观察抓取结果与排障，不修改任何数据。

## 非目标

- 不做编辑、删除、重抓、重放或重新解析；
- 不做全文检索、复杂查询或分析看板；
- 不把 raw 中的 HTML / 脚本当页面渲染；
- 不返回完整 raw 到列表，避免一次响应过大。

## 用户场景

- 作为运维人员，我希望按渠道和时间筛选最近入库的原始条目，判断抓取是否正常；
- 作为排障人员，我希望打开一条 source 的 raw 与关联 detail，判断失败出在抓取还是解析；
- 作为分析人员，我希望确认 detail 是否已抓取，以及原始载荷是否完整。

## 契约

| 项 | 内容 |
| --- | --- |
| 涉及聚合 | `data_source` / `data_detail` / `channel` |
| 新增/修改端点 | 本文「端点与 DTO」；匿名只读访问（用户系统暂缓，ADR 0014） |
| 新增错误码 | 参数错误 `400 validation`；不存在 `404 not_found` |
| 前端路由 | `/raw-data`、`/raw-data/sources/:id` |

### 端点与 DTO

| 端点 | 说明 |
| --- | --- |
| `GET /api/raw-data/sources` | source 分页列表；支持 `channelId`、`from`、`to`、`execStatus`、`dataStatus`、`categoryId`（直属分类）、`adapter`、`recordKey`（精确）、`hasDetail`、`page`、`pageSize` |
| `GET /api/raw-data/sources/{id}` | source 详情；包含 `rawBase64` 与 `rawSize` |
| `GET /api/raw-data/sources/{id}/details` | 指定 source 下的 detail 分页列表；`page`、`pageSize` |
| `GET /api/raw-data/details/{id}` | detail 详情；包含 `rawBase64` 与 `rawSize` |

通用约定：

- `from` / `to` 为 UTC ISO 8601；`page` 从 1 开始；`pageSize` 1–100，默认 20；
- 列表按 `createTime desc, id desc` 稳定排序；
- 列表不返回 raw，只返回 `rawSize`；详情返回 `rawBase64`，前端按 UTF-8 文本展示或下载；
- 所有响应均为只读；不暴露 `POST/PUT/PATCH/DELETE`。

`RawDataSourceListItem`：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `id` | number | source 主键 |
| `channelId` | number | 渠道主键 |
| `channelName` | string | 渠道名（联表） |
| `detailCount` | number | 关联详情数量 |
| `adapter` | string | 列表适配器编码快照 |
| `recordKey` | string | 资源唯一键 |
| `dataStatus` | string | `normal` / `filtered` / `dead` / `paywalled` |
| `execStatus` | string | `pending` / `running` / `failed` / `success` |
| `rawSize` | number | 原始载荷字节数 |
| `createTime` / `updateTime` | string | UTC ISO 8601 |

`RawDataSourceDetail` 在列表字段基础上增加：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `rawBase64` | string | 原始载荷 Base64 |
| `rawEncoding` | string | 固定 `base64` |

`RawDataDetailListItem`：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `id` | number | detail 主键 |
| `sourceId` | number | 来源 source |
| `fetchUrl` | string | 实际请求地址快照 |
| `adapter` | string | 详情适配器编码快照 |
| `recordKey` | string | 内容唯一键 |
| `dataStatus` | string | 数据事实 |
| `execStatus` | string | 执行进度 |
| `rawSize` | number | detail 原始载荷字节数 |
| `createTime` / `updateTime` | string | detail 创建/更新时间（UTC ISO 8601） |

`RawDataDetailDetail` 在列表字段基础上增加 `rawBase64` 与 `rawEncoding`。

## 验收标准

- [x] 页面与 API 匿名可访问（用户系统暂缓，ADR 0014）；未来用户系统回归后按 auth.md 重新引入访问控制。
- [x] 页面只读：不提供创建、编辑、删除、重抓入口；API 不暴露写方法。
- [x] source 列表支持按渠道、时间范围、`exec_status` 与 `data_status` 过滤；分页稳定，`pageSize` 超过 100 被拒绝或钳制。
- [x] 列表显示渠道、adapter、record_key 摘要、`data_status`、`exec_status`、raw 大小与创建/更新时间。
- [x] source 详情显示 raw 与关联 detail 列表；raw 只按纯文本展示，不执行 HTML / 脚本。
- [x] detail 显示 `fetch_url`、adapter、`data_status`、`exec_status` 与 raw。
- [x] 空结果、加载中、请求失败都有明确状态，不把错误当空数据。
- [x] 所有查询经 admin API，不直连数据库；raw 内容不进入前端全局 store。

## 边界与异常

资源查询须保留地址中的渠道、直属分类和详情条件。无法识别筛选值时应允许重置，禁止静默切换到更大的查询范围或把无效值解释为无详情。

- 空数据：显示空态，不报错。
- 超大 raw：详情返回 base64；前端默认截断展示并提供下载，避免一次性渲染超大文本。
- 二进制或非 UTF-8 raw：按 UTF-8 解码失败时显示十六进制/下载入口，不静默丢弃。
- 并发/重复提交：本规格只读，不适用。
- 网络失败：统一错误态，可重试；不得乐观显示不存在的数据。

## 验收结论

[list-scope.spec.ts](../../web/tests/list-scope.spec.ts) 核对原始数据和渠道导航使用同一分类条件、详情否定筛选和异常地址的历史往返。[real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) 在演练库核对长整数渠道查询为空，重置后恢复可见资源。

2026-12-16 补齐 [RawDataPage.tsx](../../web/src/pages/RawDataPage.tsx) 与 [Reader.tsx](../../web/src/features/raw-data/Reader.tsx)。时间按 UTC 输入，详情目录与资源列表独立翻页。长文本支持逐段查看，二进制保留限长预览。单条读取仍传输完整载荷。

- [RawDataApiTests.cs](../../tests/k-spider-admin-tests/RawDataApiTests.cs) 覆盖查询参数、只读边界、列表与正文响应。
- [preview.test.ts](../../web/src/features/raw-data/preview.test.ts) 与 [configuration-reading.spec.ts](../../web/tests/configuration-reading.spec.ts) 覆盖 JSON 原文、超长输入、筛选回退、多条详情、HTML 纯文本和二进制下载。
- 离线覆盖使用内存仓储与模拟 API。PostgreSQL 的过滤和计数另由 Live 用例核验。
