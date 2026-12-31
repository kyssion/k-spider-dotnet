# k-spider web 技术文档

> 状态：持续更新
> 最后更新：2026-12-31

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
- Recharts 3（图表选型，当前构建用量见本文「全包体积优化」）；
- Vitest + Testing Library + jsdom（组件测试，仅 devDependencies）；
- Playwright（页面 E2E）。

不引入运行时 UI 组件库、表格库或表单库：基础组件用原生 HTML + Tailwind + `tailwind-merge`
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

[eslint.config.js](../../web/eslint.config.js) 对生产代码检查页面直接调用 `fetch`、基础组件反向导入和 API 层静态导入 UI 的常见写法。别名间接调用、动态加载和静态资源例外仍需评审。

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
| `/nodes` | 节点状态 | 持久镜像和采集连接的能力目录 | [0026-console-triage.md](../40-specs/0026-console-triage.md) |
| `/raw-data` | 原始数据浏览 | `GET /api/raw-data/sources` | [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md) |
| `/raw-data/sources/:id` | 原始数据详情 | 详情与 raw | [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md) |
| `/articles` | 文章 | 见本文「文章和运行状态」 | [0014-operations.md](../40-specs/0014-operations.md) |
| `/operations` | 运行保障 | 告警、作业与保留期 | [0014-operations.md](../40-specs/0014-operations.md) |
| `*` | 404 | 无 | 本页 |

- 用户系统暂缓期间全部页面匿名可访问（ADR 0014）；登录/账号路由已移除，未来回归时按 auth.md 重建。
- 总览用 CSS 绘制环图，原始数据、文章和运行保障路由共用延迟加载块，包含原文阅读器、加工查询及这些页面专用的 API，分块规则见 [vite.config.ts](../../web/vite.config.ts)。
- 失败任务可从列表或抽屉确认重新执行。交互见 [0009-task-retry.md](../40-specs/0009-task-retry.md)。
- [TaskTable.tsx](../../web/src/features/tasks/TaskTable.tsx) 定义任务列和空态，[TaskControls.tsx](../../web/src/features/tasks/TaskControls.tsx) 展示行操作与派发回执。重派后即使原任务移出列表，回执仍按原编号打开详情。
- `?task=` 在侧滑抽屉中展示任务，优先复用当前页记录；未命中时按 ID 请求 `GET /api/tasks/{id}`，不改变原列表的筛选和页码。

重放确认后按详情区间在当前标签页会话中保留未确认的请求编号。刷新或离开后再次确认同一区间沿用原编号，收到回执后主动提交生成新编号。存储不可用时提示用户，仅保证当前面板的重试。服务端去重范围见 [admin.md](admin.md)「文章与运行保障」。

渠道配置维护沿用渠道页，写入和目录接口见 [admin.md](admin.md)「配置维护」，交互见 [0005-channel-configuration.md](../40-specs/0005-channel-configuration.md)。
[ConfigurationDialog.tsx](../../web/src/features/channels/ConfigurationDialog.tsx) 绑定打开时的版本，冲突时保留输入，重新打开后再核对。适配器目录刷新失败时保留已加载的表单，允许原地重试，目录恢复前暂停提交。
[ConfigurationFields.tsx](../../web/src/features/channels/ConfigurationFields.tsx) 组装表单。[channelAdapters.ts](../../web/src/features/channels/channelAdapters.ts) 按实际目录匹配预设与默认详情，选择框和能力预览共用配对结果。[channelPlan.ts](../../web/src/features/channels/channelPlan.ts) 区分重新套用预设和切换试采、追新方案，后者仅重置预算输入并更新模式和调度开关，保留已编辑的解析规则。[ScheduleFields.tsx](../../web/src/features/channels/ScheduleFields.tsx) 控制固定间隔与日历字段的切换。写入参数组装见 [configuration.ts](../../web/src/features/channels/configuration.ts)。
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

- 所有可操作元素可键盘到达，焦点环使用 `--ring`；弹窗和抽屉支持 `Esc` 关闭与焦点回收。确认写入期间锁定关闭和重复提交。读取失败允许原处重试，写入失败按「数据请求与缓存」核对目标。
- 图标按钮必须有 `aria-label`；表格有 caption/aria 描述；表单错误与字段关联。
- 动效 150–200ms，尊重 `prefers-reduced-motion`；不使用无意义动画。
- 颜色对比度满足 WCAG AA；暗色主题单独检查。

渠道表单允许选择间隔或日历模式。调度摘要保留输入的时区，规则见 [distributed.md](distributed.md)「渠道调度」。财经预设填入两个适配器和可编辑的规则，不改变调度开关、渠道状态或无关扩展。见 [0013-news-presets.md](../40-specs/0013-news-presets.md)。专用列表仅在配套适配器已登记时提供预设，见 [0016-news-sources.md](../40-specs/0016-news-sources.md)。[0030-json-articles.md](../40-specs/0030-json-articles.md) 的专用 JSON 入口、主机和字段只读，仍可设置批量和请求间隔。

## 核心流程

### 应用启动

1. 应用直接渲染控制台外壳与路由页面，无登录态检查（ADR 0014）。
2. 页面数据由 feature hooks 按需拉取；错误走统一错误态。
3. 用户系统回归后再引入启动时的会话检查与路由守卫。

### 数据请求与缓存

- 页面通过 feature hooks 调用 `web/src/api/endpoints/`，不直接拼 URL 或 `fetch`。
- Query key 统一由 `web/src/lib/query-keys.ts` 生成，避免字符串散落。
- [ChannelsPage.tsx](../../web/src/pages/ChannelsPage.tsx) 维护 URL、筛选、分页与配置窗口。[CategoryPanel.tsx](../../web/src/features/channels/CategoryPanel.tsx) 负责分类树和窄屏收起后的键盘焦点。[queries.ts](../../web/src/features/channels/queries.ts) 仅在分类、状态和页大小不变时保留旧页。[ChannelTable.tsx](../../web/src/features/channels/ChannelTable.tsx) 在占位期间禁用行写操作，切换查询范围时清除暂停确认和恢复错误。配置窗口同样绑定打开时的范围，独立于列表加载状态，冲突后重读失败仍保留草稿。
- [ChannelDetailPage.tsx](../../web/src/pages/ChannelDetailPage.tsx) 按渠道主键隔离暂停、恢复和建单状态。[TasksPage.tsx](../../web/src/pages/TasksPage.tsx) 的行选择只在打开时的查询范围内有效。地址变化时清除行选择，按新地址的任务参数定位。抽屉切换范围或编号就重新建立确认状态，同范围、同编号的数据更新沿用原操作意图。
- 写操作等待相关查询刷新，不做乐观更新。[PauseChannelDialog.tsx](../../web/src/features/channels/PauseChannelDialog.tsx) 和 [taskActions.ts](../../web/src/features/tasks/taskActions.ts) 遇到 `409` 保留冲突提示并撤下原确认。任务重读后即使仍为同一种失败，也要重新点「重新执行」再确认，不能切换成取消。`503` 明确返回推送失败时仍可手动再试。恢复渠道同样在冲突后重读。读取失败时不沿用旧数据写入，重试只发查询。
- 运行保障页的 [ResumeDialog.tsx](../../web/src/features/operations/ResumeDialog.tsx) 与 [FaultPanel.tsx](../../web/src/features/operations/FaultPanel.tsx) 通过 [useDiagnosticNavigation.ts](../../web/src/features/operations/useDiagnosticNavigation.ts) 把恢复目标限定在打开时的历史位置。作业、主机或隔离恢复失败后禁用原确认，[queries.ts](../../web/src/features/operations/queries.ts) 等待活动查询刷新，关闭窗口后按最新列表重新核对。新建重放仍使用独立的请求编号。
- [JobPanel.tsx](../../web/src/features/operations/JobPanel.tsx) 对照当前页的暂停重放与打开时的快照，按编号、区间、游标和更新时间原文核对，忽略行序。对象变化、移出列表或轮询首次失败就作废确认，即使自动重试读回原值也须重新打开。历史位置改变则直接关窗。已发起的写请求仍显示自己的回执。服务端的并发边界见 [roadmap.md](../00-overview/roadmap.md)「M29 回归与回退」。
- [operations.ts](../../web/src/api/endpoints/operations.ts) 按行核对重放范围。起止必须是有序的正安全整数，游标为零时从起点继续，否则游标须在区间内。暂停时还须严格小于终点，核对后才加一。异常行显示“编号无法核对”，不展示失真的区间和游标，也不提供恢复按钮。其他作业仍可查询和操作。
- [query-client.ts](../../web/src/app/query-client.ts) 默认对网络异常和 5xx 最多重试两次。状态小于 500 的 `ApiError` 和写请求默认不重试，具体查询可单独关闭重试。
- [useListParams.ts](../../web/src/lib/useListParams.ts) 按当前查询串建立快照。页面提交完整的 `URLSearchParams`，历史写入与替换仍交给 React Router。渠道编辑、任务行选择按查询串决定是否清除，运行保障的确认则绑定完整历史位置。
- 渠道和任务列表用 [listParams.ts](../../web/src/lib/listParams.ts) 更新单个筛选参数并重置页码，翻页保留筛选。列表页码、渠道详情路由与 [ReplayPanel.tsx](../../web/src/features/operations/ReplayPanel.tsx) 的重放区间按十进制原文校验后才转换为正安全整数。非法页码回到首页，非法详情地址不查询，非法重放区间不进入确认。
- [ChannelsPage.tsx](../../web/src/pages/ChannelsPage.tsx) 的 `category` 与 [RawDataPage.tsx](../../web/src/pages/RawDataPage.tsx) 的 `categoryId`、`channelId` 用 `filterId` 区分缺省、正长整数和非法值。超过 JS 安全范围的有效编号按十进制文本查询，不能预填数字关联主键。资源的 `hasDetail` 只接受 `true` 和 `false`。这些单值条件为空、重复或非法时不挂载列表、行操作和阅读器，保留原地址，提供重置链接。
- [articleFilters.tsx](../../web/src/features/operations/articleFilters.tsx) 提交关键词、渠道、状态和发布日期。渠道编号只经过查询字符串，保留原文供服务端按长整数解析。先转成 JS 数字可能查询另一个渠道，静默丢弃非法条件又会扩大查询范围。
- [client.ts](../../web/src/api/client.ts) 的 `apiPage`、`apiRows` 和 `apiDetail` 校验需要按数字主键定位的响应。列表内任一主键无法表示为正安全整数，或详情编号与请求不符，整次查询按异常响应处理。发起写入前再次校验目标及分类关联编号。主机核对和暂停作业按用户确认的对象选择端点，主机使用 UUID。
- [format.ts](../../web/src/lib/format.ts) 对任务快照、渠道配置和原文预览只调整 JSON 的结构空白，避免重新序列化改变数字、重复键和转义。原文复制和下载仍使用未格式化内容。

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
- [client.ts](../../web/src/api/client.ts) 按端点核对成功状态。查询需要 JSON 对象或数组，创建和受理操作还要校验对应的正安全整数编号，空响应命令只接受 204。格式异常生成前端本地 `invalid_response`，保留 HTTP 状态，不把未确认的写操作当作成功。此检查不覆盖每个 DTO 字段。
- `web/src/api/errors.ts` 定义 `ApiError`（status、code、message），页面按 code/status 决定展示方式。
- DTO 类型集中在 `web/src/api/types.ts` 或 `web/src/api/endpoints/`；与 admin 契约保持同名、同语义。
- 契约稳定后评估由 OpenAPI 生成类型；在此之前手写 DTO，变更时必须同步本文与对应规格。

### admin 接口依赖

- 接口范围与实现状态见 [admin.md](admin.md)「REST 端点状态」。
- 原始数据浏览与总览端点设计见 [0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md) 与
  [0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md)；实现完成前页面使用空态占位，不造 mock 数据。
- `raw` 只按纯文本/JSON 展示，不渲染 HTML，不使用 `dangerouslySetInnerHTML`；详情提供复制/下载。

### 文章和运行状态

运行保障按需查询 [admin.md](admin.md)「分渠道文章质量」，允许刷新、失败重试和按样例查看原文。无分母或延迟样本时显示缺测，区别于已知零值。

文章列表把查询取消信号传到统一 HTTP 客户端，切换筛选或离开页面时停止无人订阅的旧请求，仍有其他订阅者的同条件请求继续。

`/articles` 支持按渠道、关键词、发布时间和加工状态筛选，列表与详情标明当前原文匹配状态，详情只渲染文本，提供原文定位和重放确认。`/operations` 展示运行告警、加工进度、采集时间与只读保留期预览，支持筛选作业、按入队编号追踪和恢复暂停的重放。接口见 [admin.md](admin.md)「文章与运行保障」。

### 运行排查

[ChannelDiagnostics.tsx](../../web/src/features/operations/ChannelDiagnostics.tsx) 在运行保障的完整快照内按 `channel` 搜索名称，输入 `#编号` 精确定位。选项 `scope` 可限定待核对、有待回填或有到期资源。待核对汇集明确指向渠道的告警和异常字段，普通排队与到期预览单独筛选。该视图不改变告警口径。每页十条，`channelPage` 与作业页码独立，切换条件保留重放预填值。手动刷新同时重读监控、加工作业和当前显示的隔离批次。

[diagnostics.ts](../../web/src/features/operations/diagnostics.ts) 优先使用 [admin.md](admin.md)「运行诊断」的结构化字段。级别筛选仅改变告警列表。关联渠道须在本次快照内，任务清单必须全部为有效编号。旧服务才使用文案匹配，无法确认时保留原文。异常样例走原始数据详情。从渠道或任务详情进入时定位到 `#diagnostics`。最新任务和带报告的任务分别显示，时间与影响范围按渠道汇总。

[TrendPanel.tsx](../../web/src/features/operations/TrendPanel.tsx) 在展开时独立查询并每五分钟更新。切换指标复用相同窗口的数据，折叠后停止轮询。原生 SVG 保留时间间隔，可用指针或键盘滑块核对所选读数及控制台时区下的时间。峰值只统计窗口中实际返回的有效读数。

[NodesPage.tsx](../../web/src/pages/NodesPage.tsx) 独立读取节点镜像和上报目录，只有后者用于能力排查。每十五秒刷新连接负载和最近联系时间，达到或超过配置上限时标记提示。旧服务缺少负载时只显示能力。[CrawlFields.tsx](../../web/src/features/channels/CrawlFields.tsx) 逐节点列出版本、适配器和域名缺口。能力匹配不表示节点有空位。任务页传递完整 UUID 到既有 `nodeId` 筛选，可叠加状态和页码。编号无效时不查询列表，切换条件不沿用旧行。

[TaskHostReview.tsx](../../web/src/features/tasks/TaskHostReview.tsx) 与运行保障通过 [monitoring.ts](../../web/src/api/endpoints/monitoring.ts) 共用只读快照请求。任务页仅在操作员主动核对时发起请求，依据 v1 任务包的列表入口显示该主机最近一次查询的等待信息。仅统计局旧快照省略规则时使用 v1 固定主机，不读取新建渠道预设。无法核对地址时省略入口，未报告等待也不能据此断言重派会成功。判据见 [distributed.md](distributed.md)「采集故障与主机冷却」。

### 试采与持续运行

新建非快讯财经渠道套用预设时默认持续追新（skip，列表保存上限 10000，详情每轮 20）。列表上限留空沿用详情上限，切换到覆盖、追加或单条试采时不提交独立列表预算。单条试采使用 overwrite、批量 1 并关闭定时调度。切换为持续追新不会主动启用调度。编辑旧渠道不会自动切换方案，重新套用预设会重填采集规则。

运行保障并列展示最新任务与历史产出，单列主机冷却与待核对许可。操作员核对主机及等待要求后才能二次确认，冲突时刷新。渠道详情待办按原因展示，异常计数与异常时间分别给出条数和样例资源编号，旧响应缺少字段时省略对应提示。另展示最久未推进的可执行重放、等待起点与游标，旧响应缺项时不推算进度。

运行保障按 [admin.md](admin.md)「持续运行接口」展示任务产出、追新已提交页、中断位置与停止原因，兼容旧版缺失原因的报告，区分详情存储拒写与文章增量拒写。恢复时核对渠道、资源与操作编号并二次确认，确认失效条件见本文「数据请求与缓存」。

### 阅读和快讯入口

文章页按 [admin.md](admin.md)「文章阅读筛选」保留日期、渠道、状态、关键词和页码。可在抽屉连续翻阅并核对当前原文，源站发布时间与最近加工分开显示。快讯预设按 [crawler.md](crawler.md)「列表全文快讯」锁定分页与写入方式，不主动开启调度。

[articleTable.tsx](../../web/src/features/operations/articleTable.tsx) 展示查询结果、纯文本命中片段和分页入口，与 [ArticleDrawer.tsx](../../web/src/features/operations/ArticleDrawer.tsx) 共用 [articleMetadata.tsx](../../web/src/features/operations/articleMetadata.tsx) 的加工状态和发布时间。文章和作业复用 [recordColumns.tsx](../../web/src/components/data/recordColumns.tsx) 的更新时间列。

[ArticlesPage.tsx](../../web/src/pages/ArticlesPage.tsx) 统一管理列表导航、选中项和在途翻页。只在抽屉主动跨页时替换当前历史条目并沿用阅读位置。普通导航重新建立列表，卸载或关闭时使旧翻页回调失效。成功和失败响应均需核对阅读轮次与当前地址。文章查询在进入缓存前由 [client.ts](../../web/src/api/client.ts) 核对请求页码、页大小、总数与末行位置。结果收缩允许返回空页。跨页失败、空页、页大小改变或相邻条目重复时保留当前稿件与地址。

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

### 全包体积优化

2026-12-31 M29.8 以 `c932dab` 为起点。首次拆分全包 JS gzip 达到 140037 字节。筛选和表格改用独立渲染函数，翻页等待与错误共用一个状态。重新构建并执行 `pnpm --dir web run check:bundle --routes`，六条入口路由各从 123868 增至 123885 字节，数据页面仍按需加载，延迟脚本从 16117 降至 16097 字节。另四条路由各自及全包 JS 原始大小从 444298 降至 444164 字节，gzip 从 139985 降至 139982 字节，距预算还剩 18 字节。十条路由的 CSS gzip 均为 7809 字节。

2026-12-31 M29.3–4 初版全包 JS gzip 为 140182 字节。[cn.ts](../../web/src/lib/cn.ts) 的调用方只传字符串、条件空值和兼容的数组，直接用合并器拼接即可，已声明的 `clsx` 不再进入产物。重放回执复用编号校验。构建后执行 `pnpm --dir web run check:bundle --routes`，六条入口路由 JS gzip 为 123868 字节，另四条为 139985 字节。全包 JS 原始 444298 字节，gzip 余量 15 字节。CSS gzip 仍为 7809 字节。

2026-12-31 M29 首批修复后，按下文相同构建和路由测量方式复测。六条入口路径各加载 124015 字节 JS gzip，另四条各加载 139906 字节。全包 JS 原始 444174 字节，gzip 距原预算还剩 94 字节。十条路径的 CSS gzip 都是 7809 字节。

2026-12-31 M28.9 以 `22fb2fc` 为基线。原入口中四处状态列和四处更新时间列共用布局及渲染规则，提取到 [recordColumns.tsx](../../web/src/components/data/recordColumns.tsx)。只做列复用和组件拆分时，全包 JS 原始大小降至 444609 字节，gzip 却增至 140049 字节。改为单独引入主机核对所需的快照请求后，执行 `pnpm --dir web run build` 和 `pnpm --dir web run check:bundle --routes`。按实际加载的文件合计字节，未改压缩配置和预算。

| 冷启动路径与统计范围 | 原 JS 字节 | 现 JS 字节 | 原 JS gzip 字节 | 现 JS gzip 字节 |
| --- | ---: | ---: | ---: | ---: |
| `/`、`/adapters`、`/channels`、`/channels/1`、`/tasks`、`/nodes` 各自 | 395470 | 395184 | 123983 | 124005 |
| `/raw-data`、`/raw-data/sources/1`、`/articles`、`/operations` 各自及全包 | 444798 | 444162 | 139948 | 139895 |

各路由和全包 CSS 均保持原始 35384 字节、gzip 7809 字节。入口 JS gzip 增加 22 字节，任务抽屉主动核对主机时省去原先 15965 字节的延迟脚本。全包 JS gzip 余量为 105 字节。

2026-12-31 M28.3–4 在 `aad33c5` 上增加筛选和阅读保护后，JS gzip 达到 140156 字节。统一读取列表参数、提交导航及清除过期选择后，执行 `pnpm --dir web run build` 和 `pnpm --dir web run check:bundle --routes`。六条入口路由加载 123983 字节，另外四条多加载 15965 字节。全包 JS 原始大小 444798 字节，gzip 139948 字节，原预算余量 52 字节。十条路由 CSS gzip 均为 7809 字节。

2026-12-31 M28.1 沿用下述构建和十条路由的测量方法。相对 `d811177`，入口 JS gzip 保持 123954 字节，数据块增至 15792 字节。全包 JS 原始大小为 444478 字节，gzip 为 139746 字节，预算余量为 254 字节。各路由 CSS gzip 均为 7809 字节。

2026-12-31 M27.9 在 `10a54bf` 和拆分后分别执行 `pnpm --dir web run build` 与 `pnpm --dir web run check:bundle --routes`。提取节点和诊断列后，[listParams.ts](../../web/src/lib/listParams.ts) 集中处理局部筛选和空值清除。六条入口路由 JS gzip 从 123872 增至 123954 字节，另四条还加载数据块，该块从 15826 降至 15724 字节。全包 JS 原始大小从 444728 降至 444211 字节，gzip 从 139698 降至 139678 字节，原预算余量 322 字节。十条路由 CSS gzip 均为 7809 字节。

以 Vite `build({ build: { write: false } })` 的各 JS 块 `modules` 对照 [package.json](../../web/package.json) 的直接运行依赖。入口包含 React、React DOM、TanStack Query、Zustand、clsx 和 tailwind-merge，数据块也使用查询库。react-router-dom 的重导出最终落在 react-router。Recharts 已声明，两个块均未包含该库，[TrendPanel.tsx](../../web/src/features/operations/TrendPanel.tsx) 自行绘制趋势。此次保留选型和锁文件。

2026-12-30 M27.3 用 `pnpm --dir web run check:bundle --routes` 复测十条路由，六条入口路由 JS gzip 为 123872 字节，另四条为 139698 字节。全包 JS 原始大小为 444728 字节，gzip 余量 302 字节，CSS gzip 仍为 7809 字节。

2026-12-30 M27.2 对照 `a130940`，六条入口路由 JS gzip 从 123725 增至 123729 字节，另外四条从 139552 增至 139555 字节。全包 JS 原始大小 444537 字节，gzip 余量 445 字节，CSS gzip 保持 7809 字节。

2026-12-30 渠道页拆分前后均用 `pnpm --dir web run check:bundle --routes` 测量生产构建。六条入口路由的 JS gzip 从 123532 增至 123725 字节，另外四条从 139358 增至 139552 字节。全包 JS 原始大小从 444063 增至 444482 字节，gzip 余量 448 字节。十条路由的 CSS gzip 均保持 7809 字节，预算未调整。

[vite.config.ts](../../web/vite.config.ts) 按 [0041-web-minification.md](../20-adr/0041-web-minification.md) 仅在生产构建启用 Terser 两轮压缩。[Icon.tsx](../../web/src/components/ui/Icon.tsx) 用路径字符串表示单路径图标，保留特殊描边和独立形状。

2026-12-30 增加查询与写入编号校验后，JS gzip 一度达到 140125 字节。检查产物发现 [cn.ts](../../web/src/lib/cn.ts) 的校验器集合还包含图像、阴影等未使用的规则。改为只匹配控制台所用的数值、字号和长度后，配合共用 JSON 缩进，十条路由复测中六条加载 123532 字节 JS gzip，四条加载 139358 字节。全包原始 JS 444063 字节，gzip 余量 642 字节。新增动态单位或任意值时用 [cn.test.ts](../../web/src/lib/cn.test.ts) 与默认规则对照。

2026-12-30 完成文章编号、重放和分页输入修复后，`pnpm --dir web run check:bundle --routes` 复测十条路由。六条加载 123917 字节 JS gzip，四条加载 139898 字节。全包原始 JS 445357 字节，gzip 余量仅 102 字节。下一次增加交互前先排查重复引入和共享组件的实际使用量。

2026-12-29 完成回执校验和列表整理后，在相同源码上对照 Terser 的 `reduce_funcs`。关闭这项单次调用函数内联优化后，原始 JS 从 444618 增至 445330 字节，gzip 从 139999 降至 139861 字节，两个数值均在原有预算内。`pnpm --dir web run check:bundle --routes` 复测十条路由，六条只加载入口，另外四条同时加载数据页面。与本次评审起点相比，入口 gzip 从 123914 降至 123854 字节，全包 gzip 从 139941 降至 139861 字节。后续增加页面功能前需复测余量。

2026-12-25 增加 [0027-monitoring.md](../40-specs/0027-monitoring.md) 后，以 Vite 的 build API 在同一工作区分别执行默认压缩和两轮压缩，并对生产产物运行 `pnpm check:bundle --routes`。十条路由按实际发起 API 请求时已加载的文件计量，接口使用隔离响应。下表单位为字节。两组构建均未改变预算，CSS gzip 均为 7784。

| 脚本 | 本轮起点 | 新功能与默认压缩 | 新功能与两轮压缩 |
| --- | ---: | ---: | ---: |
| 全包原始 | 435475 | 440167 | 435358 |
| 全包 gzip | 137891 | 139729 | 136640 |
| 入口 gzip | 125136 | 125469 | 122666 |

[cn.ts](../../web/src/lib/cn.ts) 通过 tailwind-merge 的自定义配置合并组件使用的样式。新增工具类时应检查同前缀的不同属性和单向覆盖关系。[cn.test.ts](../../web/src/lib/cn.test.ts) 从 TSX 字符串提取静态工具类，两两对照完整默认配置。动态拼接的类名不在该扫描范围内。

[index.css](../../web/src/index.css) 直接定义固定阴影、徽标内描边、输入焦点和悬停效果，排除合并规则表与非样式标识符 filter、outline。焦点样式与布局覆盖在 [configuration-reading.spec.ts](../../web/tests/configuration-reading.spec.ts) 通过浏览器的计算样式复核。

2026-12-25 在加入运行排查功能前，同一工作区先后执行生产构建和 `pnpm check:bundle --routes`。十条路由中，六条只加载入口脚本，另四条还加载数据页面块。下表单位为字节。

| 资源 | 优化前 | 优化后 |
| --- | ---: | ---: |
| 全包 JS 原始 | 443682 | 424649 |
| 全包 JS gzip | 139954 | 134692 |
| 入口 JS gzip | 128612 | 123351 |
| 全包 CSS 原始 | 39688 | 35119 |
| 全包 CSS gzip | 8276 | 7754 |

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
