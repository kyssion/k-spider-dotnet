# 功能与数据源清单

> 状态：持续更新
> 最后更新：2026-12-26

k-spider 的能力与数据源清单，按域组织。本文只描述"有什么 / 现状 / 缺口"，不定义规则与机制；规则分别以 [data-model.md](../10-architecture/data-model.md)、[crawler.md](../10-architecture/crawler.md)、[distributed.md](../10-architecture/distributed.md)、[auth.md](../10-architecture/auth.md) 为准。

除特别标注外，本清单为平台目标能力；模块级落地状态以 [README.md](../../README.md) 状态表为准。

## 采集功能

### 数据源清单

v2 的首条渠道为国家统计局最新发布，见 [0007-stats-channel.md](../40-specs/0007-stats-channel.md)。新浪财经滚动和每日经济新闻头条预设见 [0013-news-presets.md](../40-specs/0013-news-presets.md)。证监会要闻和同花顺财经要闻见 [0016-news-sources.md](../40-specs/0016-news-sources.md)。华尔街见闻免费文章和东方财富财经导读见 [0030-json-articles.md](../40-specs/0030-json-articles.md)。格隆汇和同花顺快讯见 [0033-inline-flashes.md](../40-specs/0033-inline-flashes.md)。下表只列 v1 曾实现的源。

| 源 | 内容域 | 数据形态 | 管线表达 |
|---|---|---|---|
| 东方财富 | 财经 | 新闻列表+详情（35 栏目）/ 研报三类 / 盘面榜单三类 | 游标翻页 + 二段回填；窗口快照 |
| 财联社 | 财经 | 电报快讯 / 文章频道+品见 | 游标翻页（列表即全文）；游标翻页 + 详情两段 |
| 新浪财经 | 财经 | 7x24 快讯 / 文章 22 栏目 | 页码翻页（列表即全文）；页码翻页 + 整页 HTML 详情 |
| 华尔街见闻 | 财经 | live 7 频道 / 文章全量流 | 接口自带游标（列表即全文）；自带游标 + 详情接口 |
| 金十数据 | 财经 | 快讯 / 「市场参考」文章 5 栏目 | 时间游标（含边界）；页码翻页 + 详情接口 |
| 同花顺 | 财经 | 7x24 快讯 / 文章 10 栏目 | 页码翻页（列表即全文）；SSR 栏目页 + 整页 HTML 详情 |
| 格隆汇 | 财经 | live 全量流 | 游标翻页（列表即全文） |
| 每日经济新闻 | 财经 | 文章 3 栏目 | SSR 栏目页（整页即全量）+ 整页 HTML 详情 |
| 巨潮资讯 | 财经 | 沪深京法定披露公告（分类白名单） | 窗口轮询（发布即终态） |
| 国家统计局 / 中国证监会 | 政务 | 官方文件（正文全文抓取） | 列表 → 详情两段 |
| loot-drop.io | 创业案例 | 倒闭创业公司案例库（有界集合，行会修订） | 全量对账（哈希变更检测） |

### 抓取能力

- **抓取策略**：游标翻页、全量对账、窗口快照、键增量；
- **多段回填**：列表 → 详情。追新保存与积压监控见 [0018-discovery-queue.md](../40-specs/0018-discovery-queue.md)。
- **翻页控制**：自适应停止、停机回补上限、每轮批量上限；
- **多栏目**：栏目资源反查、伪栏目；
- **编码与解析**：JSON / HTML / GBK 等响应编码；
- **条目级过滤**：广告/站外跳转/付费专享/非内容形态。

机制、参数与边界见 [crawler.md](../10-architecture/crawler.md)；迁移顺序与首个适配器见 [roadmap.md](roadmap.md)「M3」；
v1 源知识与夹具登记见 [TestData/README.md](../../src/k-spider-test/TestData/README.md)。

### 反爬验证

- 能力范围：HTTP 门禁、JS / cookie 挑战、浏览器检查、验证码、载荷级风控的识别与处理；会话复用、同主机串行、失败冷却、按源策略；全局限流、代理池插件位、浏览器渲染服务。

机制与实现见 [crawler.md](../10-architecture/crawler.md)「抓取内核」。

## 存储能力

- 采集原文、加工结果与写入规则见 [data-model.md](../10-architecture/data-model.md)。
- 存储能力：原始载荷双侧留存、write_mode 三模式、retention_days 保留期、双键水位；规则见 [data-model.md](../10-architecture/data-model.md)，实现见 [crawler.md](../10-architecture/crawler.md)「数据访问」。

## 数据加工

周期加工和渠道编辑与重放保护见 [0025-scheduled-recovery.md](../40-specs/0025-scheduled-recovery.md)，控制台重放见 [0014-operations.md](../40-specs/0014-operations.md)，故障处理与结果核对见 [0015-recovery.md](../40-specs/0015-recovery.md)，异常隔离与队列推进见 [0022-queue-progress.md](../40-specs/0022-queue-progress.md)，请求保护与恢复验收见 [0023-request-and-recovery.md](../40-specs/0023-request-and-recovery.md)，独立命令见 [0010-article-batch.md](../40-specs/0010-article-batch.md)。

## 分析功能

v1 已实现基础分析（入库量趋势 / 分布 / 词频）；以下为完整目标能力，设计与边界见
[process.md](../10-architecture/process.md)，展示见 [web.md](../10-architecture/web.md)；
当前不预建分析引擎，见 [roadmap.md](roadmap.md)「暂不考虑」。

- 语义层：维度/指标/视图声明式注册；
- 查询引擎：语义查询 → SQL，查询预算制（无硬性时间窗），大查询异步化；
- 物化引擎：物化视图 / 预聚合表 / 派生表（血缘登记、刷新策略、保留期）；
- 分析 API + 前端图表（趋势/分布/词频/排行）；
- 洞察插件位（远期）：NLP、AI 摘要/RAG 作为派生表生产者。

## 控制台功能

v1 曾有总览 / 新闻 / 快讯 / 分析 / 任务 / 重放页面；前端代码已清理，仅作历史参考；v2 按以下目标重写。
页面与 API 落点见 [web.md](../10-architecture/web.md) 与 [admin.md](../10-architecture/admin.md)；用户系统已暂缓移除
（[0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)），未来认证设计见
[auth.md](../10-architecture/auth.md)。

- 总览：任务状态、管线积压、快讯实时性、反爬告警、节点状态；
- 源与渠道管理：源站分类、渠道、适配器目录与健康状态，目录范围见 [0006-adapter-catalog.md](../40-specs/0006-adapter-catalog.md)；
- 数据浏览：schema 驱动的动态表格（筛选/分页/联查）；原文支持只读浏览，schema 注册待分析层立项；
- 任务控制：手动触发、取消、失败重试（[0009-task-retry.md](../40-specs/0009-task-retry.md)）；渠道暂停/恢复经 admin 调度接口受理（任务状态在 `sys_task`，见 [distributed.md](../10-architecture/distributed.md)）；
- 派生表管理：定义/血缘/刷新触发（依赖分析层）；
- 分析看板：视图驱动的图表（依赖分析层）；
- 文章检索、原文核对与重放见本文「数据加工」。发布时间、检索与连续阅读见 [0032-article-reading.md](../40-specs/0032-article-reading.md)。分渠道产出与样例核对见 [0031-channel-quality.md](../40-specs/0031-channel-quality.md)。

首期页面规格见 [0001-auth-login-users.md](../40-specs/0001-auth-login-users.md)、
[0002-raw-data-browser.md](../40-specs/0002-raw-data-browser.md)、
[0003-channel-management.md](../40-specs/0003-channel-management.md)、[0005-channel-configuration.md](../40-specs/0005-channel-configuration.md) 与
[0004-overview-dashboard.md](../40-specs/0004-overview-dashboard.md)；其余页面按 MVP 排期。

## 运维功能

- 控制台排查、负载与趋势入口见 [web.md](../10-architecture/web.md)「运行排查」。
- 节点在途上限与文章积压诊断见 [admin.md](../10-architecture/admin.md)「加工积压和节点上限」。

v1 有配置 / 部署 / 监控基础；以下为目标能力，部署与运维目标见 [roadmap.md](roadmap.md)「M6」，
节点与调度见 [distributed.md](../10-architecture/distributed.md)。

- 配置：遵循 [AGENTS.md](../../AGENTS.md) 的配置约定；各服务专属键见对应技术文档；
- 健康探测：注册即覆盖（接口可用性/新鲜度/积压/反爬冷却），阈值按数据节奏配置；
- 告警：当前控制台与日志范围见 [admin.md](../10-architecture/admin.md)「文章与运行保障」，外部通道待规划；
- 部署：自包含发布、systemd 托管、进程优雅停机；集群行为见 [distributed.md](../10-architecture/distributed.md)；
- 启动自检见 [admin.md](../10-architecture/admin.md)「启动与监听」，基线升级由部署方执行。
