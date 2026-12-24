# k-spider web 技术文档

> 状态：持续更新
> 最后更新：2026-12-24

本文定义 web 前端的技术选型、目录结构、页面路由、API 对接、UI 设计系统与测试边界；当前已落地核心控制台页面与
组件测试。模块状态以根 [README.md](../../README.md) 状态表为准；认证接口、admin API 与
数据语义见本文「相关文档」。

## 定位与职责

顶层展示与操作界面：通过同源 admin REST API 获取数据与执行操作；不直连数据库，不承载业务规则。
用户系统暂缓（决策见 [0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)）：
控制台匿名可访问，无登录页、账号页与路由守卫；前端只负责展示时区格式化与错误态。
未来用户系统回归时按 [auth.md](auth.md) 重新设计。

前端定位是**内部运维控制台**，不是营销站点：优先保证信息密度、表格稳定性、错误可定位与首屏速度。

## 结构与约定

### 技术选型

已确定：

- React 19 + TypeScript + Vite 7；
- Tailwind CSS 4 + CSS variables 设计令牌；
- React Router 7；
- TanStack Query 5（服务端状态）；
- Zustand 5（仅客户端 UI 状态）；
- Recharts 3（图表）；
- Vitest + Testing Library + jsdom（组件测试，仅 devDependencies）；
- Playwright（页面 E2E）。

不引入运行时 UI 组件库、表格库或表单库：基础组件用原生 HTML + Tailwind + `clsx` / `tailwind-merge`
与自建 Icon 组件；表格用自定义 DataTable，大列表和作业历史均由服务端分页；表单用受控组件 + 轻量校验。决策见
[0012-web-minimal-stack-and-component-tests.md](../20-adr/0012-web-minimal-stack-and-component-tests.md)。

### 目录结构

```text
web/src/
├── app/            应用组合：providers / router / guards / error boundary
├── pages/          路由入口，只做页面组合
├── features/       业务模块：queries / mutations / 业务组件
├── components/
│   ├── ui/         通用基础组件
│   ├── layout/     AppShell / Sidebar / Topbar / PageHeader
│   ├── data/       DataTable / Pagination / FilterBar / JsonViewer / StatusBadge
│   └── feedback/   EmptyState / ErrorState / Skeleton / ConfirmDialog / Toast
├── api/            唯一 HTTP 出口、DTO 与错误归一化
├── stores/         Zustand：侧栏、主题、表格密度等 UI 状态
├── lib/            cn / format / dates / status / query-keys
├── styles/         Tailwind 与设计令牌
└── test/           Vitest 组件测试 setup 与工具
```

`web/src/features/` 与 `web/src/app/` 是对现有目录规划的补充：页面只负责路由组合，业务 hooks 与业务组件放在 feature 内，
避免所有逻辑堆在 `web/src/pages/`。

### 依赖规则

```text
app → pages → features → components
                     ↘ api → lib
```

- `web/src/components/` 不得引用 `web/src/features/` 或 `web/src/pages/`；
- `web/src/api/` 不得引用 UI；页面不得直接 `fetch`（[AGENTS.md](../../AGENTS.md) 红线 13）；
- 服务端状态只存在 TanStack Query；Zustand 不复制服务端数据；
- 筛选、分页与排序写入 URL，刷新与回退可恢复；
- 只保留一套样式体系：新增组件优先复用现有令牌与 `web/src/components/ui`。

### 路由与页面

| 路由 | 页面 | 主要数据 | 规格 |
| --- | --- | --- | --- |
| `/` | 总览 | `GET /api/overview` | [0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md) |
| `/adapters` | 适配器目录 | `GET /api/crawler-adapters/catalog` | [0006-adapter-catalog.md](../40-specs/0006-adapter-catalog.md) |
| `/channels` | 分类和渠道维护 | 见本文路由表下方的配置维护说明 | [0003-channel-management.md](../40-specs/0003-channel-management.md) |
| `/channels/:id` | 渠道详情 | 渠道详情、暂停/恢复、手动采集 | [0003-channel-management.md](../40-specs/0003-channel-management.md) |
| `/tasks` | 任务列表 | `GET /api/tasks` | 本页 |
| `/tasks?task=:id` | 任务详情 Sheet | 任务详情、取消与重新执行 | 本页 |
| `/nodes` | 节点状态 | `GET /api/nodes` | 本页 |
| `/raw-data` | 原始数据浏览 | `GET /api/raw-data/sources` | [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md) |
| `/raw-data/sources/:id` | 原始数据详情 | 详情与 raw | [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md) |
| `/articles` | 文章 | 见本文「文章和运行状态」 | [0014-operations.md](../40-specs/0014-operations.md) |
| `/operations` | 运行保障 | 告警、作业与保留期 | [0014-operations.md](../40-specs/0014-operations.md) |
| `*` | 404 | 无 | 本页 |

- 用户系统暂缓期间全部页面匿名可访问（ADR 0014）；登录/账号路由已移除，未来回归时按 auth.md 重建。
- 总览用 CSS 绘制环图，原始数据、文章和运行保障路由共用延迟加载块，包含原文阅读器、加工查询及这些页面专用的 API，分块规则见 [vite.config.ts](../../web/vite.config.ts)。
- 失败任务可从列表或抽屉确认重新执行。交互见 [0009-task-retry.md](../40-specs/0009-task-retry.md)。
- `?task=` 在侧滑抽屉中展示任务，优先复用当前页记录；未命中时按 ID 请求 `GET /api/tasks/{id}`，不改变原列表的筛选和页码。

渠道配置维护沿用渠道页，写入和目录接口见 [admin.md](admin.md)「配置维护」，交互见 [0005-channel-configuration.md](../40-specs/0005-channel-configuration.md)。
渠道表单提供统计局预设与通用采集规则编辑、适配器组合和在线匹配数量。规格见 [0008-channel-execution.md](../40-specs/0008-channel-execution.md)。

原始数据页按分类与渠道进入资源列表，阅读时保留列表查询串；详情分页独立，切换资源不沿用上一条内容。超长 UTF-8 文本可以按段阅读，HTML 仅作为原文显示。复制与下载覆盖完整载荷。

### UI 设计系统

**视觉方向**：中性色高密度控制台，单一品牌蓝作主色；细边框、轻阴影、克制动效。状态颜色只表达语义，
不作为唯一信息载体。保留现有 OKLCH 令牌，扩展成功/警告/信息、图表与状态色。

**布局**：

```text
┌──────────┬────────────────────────────────────┐
│ KSpider  │ 控制台 / 当前位置      展示时区 / 主题 │
│ 总览     ├────────────────────────────────────┤
│ 渠道     │ PageHeader：标题 / 更新时间 / 操作    │
│ 任务     │                                    │
│ 节点     │ 内容区：指标 / 状态分布 / 明细表格    │
└──────────┴────────────────────────────────────┘
```

- 桌面端侧栏可折叠到 64px；小于 1024px 时导航移入顶栏，渠道分类收起为筛选栏；小于 768px 时导航改为抽屉。
- 宽表在卡片内横向滚动，操作列固定在右侧。小于 640px 时每行按标题、状态、字段与操作纵向排列，沿用同一份表格数据和操作入口。
- 总览按指标、任务分布与节点概况、最近失败三层组织。环图与图例共用快照计数，节点插画只作装饰；
  展示边界见 [0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md)「验收标准」。
- 字体：系统 UI 字体栈；ID 与 JSON 使用等宽字体，时间与计数使用等宽数字 `tabular-nums`。
- 间距 4px 基准、8px 节奏；圆角 8–12px；阴影只用于浮层与卡片层级。

**组件分层**：

- `ui/`：Button、RefreshButton、Input、Badge、Card、Icon、Dialog（含抽屉）；
- `layout/`：AppShell（导航、面包屑、时区与主题）、PageHeader；
- `data/`：DataTable、TableToolbar、TableTime、Pagination、StatusBadge；
- `feedback/`：EmptyState、ErrorState、LoadingState。

**状态表达**：任务状态、渠道状态与节点状态统一映射为颜色 + 文案 + 图标/圆点；禁止只靠颜色区分。
暗色主题通过 `data-theme` 切换，保留跟随系统选项；状态色与图表色共用令牌。

**交互与可访问性**：

- 所有可操作元素可键盘到达，焦点环使用 `--ring`；弹窗和抽屉支持 `Esc` 关闭与焦点回收。确认写入期间锁定关闭和重复提交，失败后在原处重试。
- 图标按钮必须有 `aria-label`；表格有 caption/aria 描述；表单错误与字段关联。
- 动效 150–200ms，尊重 `prefers-reduced-motion`；不使用无意义动画。
- 颜色对比度满足 WCAG AA；暗色主题单独检查。

渠道表单允许选择间隔或日历模式。调度摘要保留输入的时区，规则见 [distributed.md](distributed.md)「渠道调度」。财经预设填入两个适配器和可编辑的规则，不改变调度开关、渠道状态或无关扩展。见 [0013-news-presets.md](../40-specs/0013-news-presets.md)。专用列表仅在配套适配器已登记时提供预设，见 [0016-news-sources.md](../40-specs/0016-news-sources.md)。

## 核心流程

### 应用启动

1. 应用直接渲染控制台外壳与路由页面，无登录态检查（ADR 0014）。
2. 页面数据由 feature hooks 按需拉取；错误走统一错误态。
3. 用户系统回归后再引入启动时的会话检查与路由守卫。

### 数据请求与缓存

- 页面通过 feature hooks 调用 `web/src/api/endpoints/`，不直接拼 URL 或 `fetch`。
- Query key 统一由 `web/src/lib/query-keys.ts` 生成，避免字符串散落。
- 列表使用服务端分页与筛选；翻页使用 `placeholderData` 保持旧页，避免闪烁。
- 写操作成功只失效相关列表/详情；不做写操作乐观更新；`409` 重新拉取并提示状态已变化。
- 查询默认重试 1 次，4xx 不重试；mutation 默认不重试。

### 错误处理

- `403`、`404`、`409`、`5xx` 与网络错误使用统一错误组件或 toast；错误信息不暴露堆栈。
- 页面必须有加载、空、错误状态；不得把错误当空数据。
- 用户系统暂缓期间无 401/CSRF 分支（ADR 0014）；回归后按 auth.md 恢复会话失效处理。

### 时间展示

- 后端保持 `timestamptz` 与 UTC，API 返回 ISO 8601 `Z` 时间；业务逻辑不做时区转换。
- 前端默认按 `Asia/Shanghai` 展示，允许用户在设置中切换展示时区；时区只影响格式化。
- 列表使用相对时间 + hover 绝对时间；详情显示绝对时间与原始 UTC；时间筛选转换为 UTC 后请求。
- 时区设置属于 UI 偏好，不写入服务端业务字段。

## 数据与接口

### API 客户端

- `web/src/api/client.ts` 是唯一 HTTP 出口：同源 `/api`、JSON 解析、错误归一化与取消信号；
  用户系统暂缓期间无 CSRF 注入与 401 跳转（ADR 0014）。
- `web/src/api/errors.ts` 定义 `ApiError`（status、code、message），页面按 code/status 决定展示方式。
- DTO 类型集中在 `web/src/api/types.ts` 或 `web/src/api/endpoints/`；与 admin 契约保持同名、同语义。
- 契约稳定后评估由 OpenAPI 生成类型；在此之前手写 DTO，变更时必须同步本文与对应规格。

### admin 接口依赖

- 接口范围与实现状态见 [admin.md](admin.md)「REST 端点状态」。
- 原始数据浏览与总览端点设计见 [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md) 与
  [0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md)；实现完成前页面使用空态占位，不造 mock 数据。
- `raw` 只按纯文本/JSON 展示，不渲染 HTML，不使用 `dangerouslySetInnerHTML`；详情提供复制/下载。

### 文章和运行状态

`/articles` 支持按渠道、关键词与加工状态筛选，列表与详情标明当前原文匹配状态，详情只渲染文本，提供原文定位和重放确认。`/operations` 展示运行告警、加工进度、采集时间与只读保留期预览，支持筛选作业、按入队编号追踪和恢复暂停的重放。接口见 [admin.md](admin.md)「文章与运行保障」。

### 试采与持续运行

新建财经渠道套用预设时默认持续追新（skip，列表保存上限 10000，详情每轮 20）。列表上限留空沿用详情上限，切换到覆盖、追加或单条试采时不提交独立列表预算。单条试采使用 overwrite、批量 1 并关闭定时调度。切换为持续追新不会主动启用调度。编辑旧渠道不会自动切换方案，重新套用预设会重填采集规则。

运行保障并列展示最新任务与历史产出，单列主机冷却与待核对许可。操作员核对主机及等待要求后才能二次确认，冲突时刷新。渠道详情待办按原因展示，异常计数与异常时间分别给出条数和样例资源编号，旧响应缺少字段时省略对应提示。另展示最久未推进的可执行重放、等待起点与游标，旧响应缺项时不推算进度。

运行保障按 [admin.md](admin.md)「持续运行接口」展示任务产出、追新已提交页、中断位置与停止原因，兼容旧版缺失原因的报告，区分详情存储拒写与文章增量拒写。恢复时核对渠道、资源与操作编号并二次确认，冲突后重新读取当前隔离记录。

## 配置

- 开发期 Vite 将 `/api` 代理到 admin REST 端口，端口分配见 [dev-workflow.md](../30-guides/dev-workflow.md)「端口」。
- 生产同源部署：`scripts/build-web.sh` 把 `web/dist` 复制到 admin 的 `wwwroot`，前端不需要代理。
- 前端只读取 `VITE_` 前缀的公共配置；不持有数据库连接、服务端密钥或节点凭据。
- 展示时区默认 `Asia/Shanghai`，用户偏好存本地；服务端时间字段保持 UTC。

## 测试与守门

- **纯逻辑**：Vitest 覆盖 `web/src/api/client.ts` 错误映射、`web/src/lib/status.ts` 映射、`web/src/lib/format.ts`、query keys、
  Zustand store 行为。
- **组件**：覆盖 `web/src/components/ui`、`web/src/components/data`、布局与反馈组件的渲染、
  交互、加载、空、错误与禁用态；每个新增组件必须补同目录测试。
- **页面 E2E**：Playwright 离线用例覆盖匿名直达总览、渠道列表/分类筛选/暂停二次确认、渠道详情、分类与渠道表单、资源筛选与详情阅读、
  任务取消二次确认与节点状态；业务 API 在用例内 mock，保持门禁离线。另有 `web/tests/live/`
  真实后端用例：真实 Chromium 访问 admin 托管产物，API 直连 admin 与 PostgreSQL，
  覆盖核心页面、渠道启停和任务取消，通过 `pnpm test:e2e:live` 手动执行。
- **门禁**：继续使用 `pnpm verify` 与 `./scripts/verify.sh`；发布目标为 ES2022，浏览器原生处理模块预加载。全部 JS 和 CSS 构建资源按类型累加，包含延迟加载的页面，另列 HTML 入口直接引用与其他资源的用量。可选的路由测量每条路径新建一个 Chromium 上下文，只允许本机构建产物，接口统一模拟 503。按实际加载文件去重、逐个计算 gzip 后相加。该报告不计接口数据，也不改变全包门禁。运行保障按 [admin.md](admin.md)「加工积压和节点上限」展示三类待办及等待与成功时间。预算以 [bundle-budget.json](../../web/bundle-budget.json) 为准，脚本见
  [check-bundle-budget.mjs](../../web/scripts/check-bundle-budget.mjs)。
- 新增页面必须有路由级 E2E 或组件测试，至少覆盖主路径与错误态；不得用截图快照代替行为断言。
- ESLint 同时启用 jsdoc 规则：导出成员必须有 JSDoc，且 `@param`/`@returns`/类型/标签与实际签名一致；C# 后端由 XML 文档编译检查参数名。
- 测试分层与当前门禁见 [testing.md](../30-guides/testing.md)「当前门禁与目标门禁」。

## 待确认事项

| 事项 | 说明 |
| --- | --- |
| 图表交互 | Recharts 图表类型、联动与大数据量降级策略 |
| 前端 i18n | 是否需要多语言；若需要先登记 ADR |
| 富文本 / HTML 注入策略 | 当前禁止 `dangerouslySetInnerHTML`；如后续确有富文本需求，先登记白名单净化方案 |
| DTO 生成 | admin 契约稳定后是否由 OpenAPI 生成 TypeScript 类型 |

## 相关文档

- [system-overview.md](system-overview.md)：模块边界与数据入口；
- [auth.md](auth.md)、[admin.md](admin.md)：未来认证设计（用户系统待定）与管理 API；
- [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md)、
  [0003-channel-management.md](../40-specs/0003-channel-management.md)、
  [0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md)：页面验收标准；
- [0012-web-minimal-stack-and-component-tests.md](../20-adr/0012-web-minimal-stack-and-component-tests.md)：前端栈与测试决策；
- [testing.md](../30-guides/testing.md)：测试分层与门禁；
- [dev-workflow.md](../30-guides/dev-workflow.md)：开发服务器、构建与 E2E 命令；
- [roadmap.md](../00-overview/roadmap.md)：M5 里程碑。
