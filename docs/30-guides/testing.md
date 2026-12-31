# 测试与门禁

> 状态：持续更新
> 最后更新：2026-12-31

日常开发先看本文「当前门禁与目标门禁」，命令见 [dev-workflow.md](dev-workflow.md)「常用命令」。排查漏稿、检索超时和加工积压时查 [measurements.md](measurements.md)。

## 测试分层

| 层 | 位置 | 是否进门禁 | 说明 |
| --- | --- | --- | --- |
| 发布切换 | [test-release.sh](../../scripts/test-release.sh) | 是 | 临时目录内验证切换、拒绝与回滚，详见本文「发布演练」 |
| 文档四检查 | `scripts/check-doc-*.mjs` | 是 | 引用、重复、结构、状态；判据见 [docs/README.md](../README.md) |
| 技能清单检查 | `scripts/check-skills-manifest.mjs` | 是 | 受管技能与磁盘一致 |
| v2 架构 / 契约守卫 | `tests/k-spider-guards/` | 是 | 解决方案布局、共享源码的链接路径与编译项目、三份 DDL 幂等及建表与守卫清单双向核对、表注释、CPM/编译门禁配置 |
| gRPC 契约 | `tests/k-spider-grpc-tests/` | 是 | v1 双向流、oneof、字段编号与类型、消息往返、执行快照 |
| admin 核心测试 | `tests/k-spider-admin-tests/` | 是 | 任务状态机、schedule、同渠道互斥、手动建单、任务生命周期、对账重派/放弃、DI 图；渠道启停、安全头、异常边界与匿名访问的 HTTP 行为（进程内 Kestrel + 内存仓储） |
| crawler 服务 | `tests/k-spider-crawler-tests/` | 是，排除 Live | 适配器发现与规则、已接入渠道的真实响应、注册与连接限制、去重键、HTTP 冷却、回填预算与异常优先级。[HttpGatewayTests.cs](../../tests/k-spider-crawler-tests/HttpGatewayTests.cs) 对照轮次取消与请求超时的许可归还 |
| process 服务 | `tests/k-spider-process-tests/` | 是，排除 Live | 解析已登记文章原文、校验批量、周期和重放参数，核对批次顺序、停机与故障汇报 |
| crawler 与 process PostgreSQL Live | 上述两个项目 | 否 | 采集轮写入、并发上限、排队取消、失败重试与重放，见本文各服务的 Live 说明。采集恢复边界见 [0019-crawl-recovery.md](../40-specs/0019-crawl-recovery.md) |
| admin PostgreSQL Live | `tests/k-spider-admin-tests/Live/` | 否 | 仓储与 TLS 双节点故障恢复，需 `K_SPIDER_LIVE_DB`，按 `TestCategory=Live` 排除 |
| 注释一致性 | `web` ESLint jsdoc + C# XML doc | 是 | `@param`/`@returns`/类型/标签与签名一致；业务项目缺失 XML 文档也会阻断；语义描述由评审确认 |
| v1 过渡测试 | `src/k-spider-test/` | 是 | 排除 `TestCategory=Live`。本地全量验证与日常 CI 均用 [check-legacy-map.mjs](../../scripts/check-legacy-map.mjs) 将本次 TRX 逐例对照 [legacy-tests.md](legacy-tests.md)，核对关联的 v2 方法仍存在 |
| 前端纯逻辑 | `web/src/**/*.test.ts` | 是 | Vitest；工具函数、格式化等可脱离 DOM 的逻辑 |
| 前端组件 | `web/src/**/*.test.tsx` | 是 | Vitest + Testing Library + jsdom；每个组件覆盖渲染、交互与加载/空/错误/禁用态 |
| 前端 E2E | `web/tests/` | 是 | Playwright；默认门禁为离线冒烟，API 在用例内 mock |
| 前端 Live E2E | `web/tests/live/` | 否 | 真实浏览器 + 真实 admin/PostgreSQL；独立演练或手动执行，匿名访问（用户系统暂缓，ADR 0014） |
| 后端 Live 连通性 | 按测试项目约定 | 否 | 依赖真实接口或线上可达，手动执行 |

### 当前门禁与目标门禁

下表是门禁判据与当前快照；**进度勾选以 [roadmap.md](../00-overview/roadmap.md) 为准**。
默认测试不连接 PostgreSQL 或新闻站点。安装依赖、还原包和审计可能需要联网。分布式故障演练单独执行。
避免把 v1 通过误读为 v2 已验证。

| 门禁 | 当前 | 目标 / 后续 |
| --- | --- | --- |
| 后端服务测试 | admin、crawler、process 与 v1 过渡测试（离线，排除 Live），PostgreSQL Live 在独立演练或手动执行 | 扩大来源与部署环境覆盖 |
| 架构 / 契约守卫 | `tests/k-spider-guards/`（解决方案、DDL、依赖基线） | 增加服务分层与错误码守卫 |
| 编译质量 | `TreatWarningsAsErrors` + 分析器 + `EnforceCodeStyleInBuild`（v2 项目） | 保持 |
| 依赖可复现 | CPM + `nuget.config` + 传递依赖钉版 | 保持 |
| 前端静态门禁 | `tsc --noEmit` + ESLint + Prettier + Vitest（纯逻辑 + 组件）+ 体积预算 | 保持；新增组件继续补测试 |
| 前端 E2E | Playwright 离线路径与真实后端 Live 路径（独立演练或手动），数量随测试集变化 | 保留离线门禁；Live 用例不进入默认门禁 |
| 依赖审计 | 后端 NuGet 审计随 restore / build。前端日常 CI 和本地联网验证共用 `audit:ci`，检查完整依赖树，高危及以上或审计请求失败均阻断。默认本地验证不请求 npm 审计服务 | 保持 |
| 注释一致性 | 后端 XML 文档生成 + 前端 ESLint jsdoc | 保持；语义描述按 DoD 评审 |
| 文档 / 技能 | 4 个文档检查 + 技能清单 | 保持 |

新增前端测试依赖已按 [0006-frontend-static-gates.md](../20-adr/0006-frontend-static-gates.md) 登记；
新增工具仍按 [AGENTS.md](../../AGENTS.md) 红线 10 先确认。

### 发布演练

日常门禁通过 [test-release.sh](../../scripts/test-release.sh) 检查切换、重复安装、缺件、额外文件、内容改动和回滚。独立的 [release-rehearsal.yml](../../.github/workflows/release-rehearsal.yml) 在推送 main、手动触发和每周一于 Linux x64 运行，使用临时数据库，不发起新闻采集。远端运行结果单独记录在 [roadmap.md](../00-overview/roadmap.md)「M8 · 生产可靠性与采集完整性」。

[rehearsal.sh](../../scripts/lib/rehearsal.sh) 核对发布版本、管理端停机探测与恢复、重放请求编号改写。含非空计划和运行中任务的专用备份在另一临时集群只读核对，必须阻断服务启动。耗时从初始化第二集群计至核对完成，不包含取回备份、人工决策、服务放行与业务恢复。外部通知送达和实际灾备指标另行验收。

自包含包的独立演练命令见 [dev-workflow.md](dev-workflow.md)「自包含发布与恢复演练」。[rehearse-release.sh](../../scripts/rehearse-release.sh) 在临时目录初始化只监听私有套接字的 PostgreSQL，载入包内基线、仓储和取消夹具，运行 v2 Live、三个发布进程和真实浏览器。在探活之外检查节点、运行保障、原文、文章、故障和作业接口，核对三种来源的增量、重放和当前文章，重启管理端观察重连。停写后恢复到空库，按 [verify-restore.sql](../../deploy/verify-restore.sql) 比对。另在副本上验证列表、正文的等长篡改与详情隔离、主机冷却、恢复编号、加工轮转标记、三类待办及进度时间、重放推进时间和人工恢复时间的变化均能检出，并核对恢复后的新写入。恢复副本缺少主机恢复唯一索引时，数据摘要仍相同，要求管理端因该表结构错误拒绝启动。另一个完整副本模拟旧版文章，运行三个角色，必须读到新心跳中的重算数量、新重放的完成记录和当前文章。退出时关闭子进程并移除临时库。禁止使用不可信的构建产物。

2026-12-24 在 macOS ARM64、PostgreSQL 16.11 上通过本机演练。另在指定 Ubuntu ARM64 测试机使用 systemd 259 和独立 PostgreSQL 18 实例，按 [deploy/README.md](../../deploy/README.md) 中三个模板替换测试身份与目录，核对单元、启动、日志、管理端重启和采集重连。强制结束加工主进程后观察到一次自动重启。停写后核对备份还原，在增加来源前后的两个包间切换并回滚，检查控制台、心跳与暂停作业。临时单元未设置开机启动。跨机和证书轮换范围见 [0011-node-access.md](../40-specs/0011-node-access.md)「验收结论」。

同日的 M7 演练使用指定测试机上的临时用户单元。先拒绝缺少运行库的回滚包，补齐后切回同一构建的另一份副本。注入一条增量拒写，确认另外两条已提交，故障第五次暂停，移除触发器后通过接口恢复至三篇。确认损坏且到期的旧任务转为 abandoned，停写备份并在空库比对成功。临时服务、数据库和目录已回收。该次 ARM64 演练不涵盖生产网络。Linux x64 执行记录见本节的远端结果入口。

2026-12-26 在 macOS ARM64、PostgreSQL 16.11 上，早期候选包曾在时钟跳变时触发 BusyListYieldsToHistoricalHost 超时。保留原期限和断言，增加容量测试时钟检查后，同包完整重跑通过。

2026-12-26 完成短词查询调整后，在同一平台核对 `875715b modified` 的 1,098 个工作区文件、包内 833 项及三份基线。发布清单 SHA-256 为 `2f073663f10b29d2888ad6168740fd12d6f0dcfa3c9c91314798a2ae50635c45`。189 个数据库 Live 与 8 个真实后端浏览器用例通过，独立实例恢复阶段耗时 612 毫秒，在途任务阻断通过。分档负载和快讯对照分别见 [measurements.md](measurements.md)「宽范围检索与加工写入」「快讯缺口的可辨识性」。

### 指定 Linux 测试机

M17 使用 `875715b` 旧包与同一提交上的未提交候选版。2026-12-24 在指定 Linux ARM64 测试机的 PostgreSQL 18.7 隔离实例复核非空库升级、回退和再升级。管理端停止与恢复均由独立探针观察。本机 PostgreSQL 16.11 生成的专用归档通过 SSH 传入，按 [verify-restore.sql](../../deploy/verify-restore.sql) 核对一致，测试机加工进程从登记样本新产出一篇文章。未切换常驻服务或访问部署库。

2026-12-24 在 Linux ARM64、PostgreSQL 18.7 上通过 SSH 验收。用 `213f0fd` 包复现副本启动前的错误拒绝。未配置计划时数据库保存空对象，原检查把非空列当作启用计划。[rehearsal.sh](../../scripts/lib/rehearsal.sh) 只允许空对象并检查在途任务，分别用有效计划和在途任务做阻断对照。用旧包基线写入样本后应用本轮系统基线，检查真实接口、取消、重连、三篇文章、还原与缺键拒绝启动。回退至旧包后再升级，两个版本分别注册节点并产生新心跳。未触发托管工作流，此结果只覆盖指定主机。浏览器与解决方案数据库测试在本机单独执行。

### 四站小批量实测

仅在取得来源访问授权后按 [dev-workflow.md](dev-workflow.md)「自包含发布与恢复演练」显式开启。[check-news.mjs](../../scripts/check-news.mjs) 每站手动建单一次，最多一页一条详情，按域名限频，要求任务成功、详情新增、标题与正文非空、来源域名和当前版本匹配。遇到跳转、验证或访问限制即停止该渠道，任何一站未通过都会使命令失败。禁止自动跟随或改用其他域名。

2026-12-24 本机隔离库使用本轮候选包复测，三站通过，一站受限，整体退出码为 1。扫描条数只代表该次响应，登记夹具的断言另见 [0016-news-sources.md](../40-specs/0016-news-sources.md)。

| 渠道 | 扫描条目 | 新增并加工 | 结果 |
| --- | ---: | ---: | --- |
| 新浪财经滚动 | 50 | 1 | 通过 |
| 每日经济新闻头条 | 28 | 1 | 通过 |
| 证监会要闻 | 未确认 | 0 | 来源响应 HTTP 302，拒绝跳转，任务取消返回 204 |
| 同花顺财经要闻 | 25 | 1 | 通过 |

### 前端 Live E2E

`web/tests/live/` 用真实 Chromium 访问 admin 托管的构建产物，API 直连真实 admin 与 PostgreSQL；
默认 `pnpm test:e2e` 通过 `testIgnore` 排除该目录，避免离线门禁依赖真实环境。

- 启动 admin 并连接目标 PostgreSQL，确认 `LIVE_BASE_URL` 可达（默认 `http://127.0.0.1:5094`）；
- 用户系统暂缓期间用例匿名执行，无需凭据（ADR 0014），执行 `cd web && pnpm test:e2e:live`；
- 写操作用例需要 `测试渠道` 与可取消任务夹具；任务夹具可用
  `web/tests/live/fixtures/cancel-task.sql` 在测试库插入；
- 凭据只从环境变量读取，不写进仓库、夹具或测试输出；
- 该层验证核心页面真实渲染、[0027-monitoring.md](../40-specs/0027-monitoring.md) 的接口与读数、渠道启停（含暂停二次确认）与任务取消写路径，不替代默认 mock E2E 的离线性与确定性。

### crawler PostgreSQL Live

[RoundLiveTests.cs](../../tests/k-spider-crawler-tests/RoundLiveTests.cs) 统一管理每例的连接、基线和清理。以下场景共用该测试类的 Live 分类与初始化入口。

- [CommitLiveTests.cs](../../tests/k-spider-crawler-tests/CommitLiveTests.cs) 通过延迟触发器区分许可、目录同步的提交错误与执行错误，故障移除后复用同一入口重试。
- [DispatchLiveTests.cs](../../tests/k-spider-crawler-tests/DispatchLiveTests.cs) 覆盖派发换代、到期与取消，[HostCooldownLiveTests.cs](../../tests/k-spider-crawler-tests/HostCooldownLiveTests.cs) 核对站点许可和共享冷却。
- [RequestLiveTests.cs](../../tests/k-spider-crawler-tests/RequestLiveTests.cs) 通过表锁分别阻塞许可申请、归属复核和冷却发布。触发器拒写时用序列核对归还次数，用 HTTP 处理器独立核对实际发送次数。
- [PageReportingLiveTests.cs](../../tests/k-spider-crawler-tests/PageReportingLiveTests.cs) 用即时和延迟约束控制第二页的故障阶段，只拒绝对应原因的进度补记。另持有任务行锁，在补记等待期间取消或提交新令牌。
- [DetailReportingLiveTests.cs](../../tests/k-spider-crawler-tests/DetailReportingLiveTests.cs) 对已领取的详情按回写动作注入不同 SQLSTATE，核对异常链、请求次数、队列和计数。用任务锁验证登记期间的取消和换代，通过节点收尾路径核对日志与任务摘要。
- [DiscoveryLiveTests.cs](../../tests/k-spider-crawler-tests/DiscoveryLiveTests.cs) 检查列表发现、扫描上限和重启回填。[ListWritesLiveTests.cs](../../tests/k-spider-crawler-tests/ListWritesLiveTests.cs) 与 [DetailWritesLiveTests.cs](../../tests/k-spider-crawler-tests/DetailWritesLiveTests.cs) 分别检查页提交和单条拒写。
- [ResourceSnapshotLiveTests.cs](../../tests/k-spider-crawler-tests/ResourceSnapshotLiveTests.cs) 验证历史资源沿用发现时的规则，[HtmlNewsLiveTests.cs](../../tests/k-spider-crawler-tests/HtmlNewsLiveTests.cs) 核对 HTML 来源的同篇原文和多轮写入。
- [SourceConsistencyLiveTests.cs](../../tests/k-spider-crawler-tests/SourceConsistencyLiveTests.cs) 使用同域的要闻与快讯，跨采集、加工和管理端对照规则切换，验收见 [0033-inline-flashes.md](../40-specs/0033-inline-flashes.md)「验收结论」。

[0028-running-recovery.md](../40-specs/0028-running-recovery.md) 的组合场景在原定时测试外增加一条预先持锁的真实列表待办，先接入受限节点，再接入可回填的节点。每个条件最多等待 35 秒，任一超时均失败。通过管理接口模拟操作员确认许可，重放首次提交后丢弃回执。浏览器刷新和会话存储异常另用离线 E2E 注入。

[ScheduledLiveTests.cs](../../tests/k-spider-crawler-tests/ScheduledLiveTests.cs) 在独立 schema 运行两个只允许各自登记域名的 worker，生产网关的底层 HTTP 处理器只返回登记的首篇列表和正文。自动调度同时验证多轮覆盖和跳过重复，核对跨重启重连、积压补齐、原文字节与文章接口。收尾先禁用隔离渠道的定时计划，保留已派任务加载渠道的条件。待任务全部终结且文章追平后再暂停渠道，立即复核同一条件。发布演练由脚本将 K_SPIDER_LIVE_PACKAGE 指向校验后的管理与加工程序，采集 worker 来自当前测试构建。单独 Live 使用同配置构建的两个子进程。仅允许使用可信包，测试账号须能启动回环服务。

使用 [dev-workflow.md](dev-workflow.md)「常用命令」中的 crawler 联调命令。专用库须初始化业务表并允许创建 schema。目录测试清理自建编码，渠道轮次测试在随机 schema 加载基线并于测试结束时删除。发现保存、积压回填和扫描边界用例见 [0018-discovery-queue.md](../40-specs/0018-discovery-queue.md)。HTTP 使用 [TestData/README.md](../../src/k-spider-test/TestData/README.md) 已登记的同篇列表和发布稿响应，外站联调另见 [getting-started.md](getting-started.md)「采集国家统计局最新发布」。

[0020-crawl-continuity.md](../40-specs/0020-crawl-continuity.md) 的复现涉及两个测试项目。分别运行 crawler 与 admin 的 PostgreSQL Live 用例，浏览器展示另由离线 Playwright 覆盖。HTTP 状态和超限响应由本地处理器注入，约束与延迟触发器只建在测试专用 schema 中。无需访问新闻外站。

[0021-operational-continuity.md](../40-specs/0021-operational-continuity.md) 联合本节与后两节的用例验收。用数据库拒写模拟许可释放失败，通过修改测试行的到期时间验证接管边界。操作界面使用离线响应分别覆盖过期编号和刷新后的确认。

[CapacityLiveTests.cs](../../tests/k-spider-crawler-tests/CapacityLiveTests.cs) 保留五个容量入口、参数校验与服务释放。[CapacitySamples.cs](../../tests/k-spider-crawler-tests/CapacitySamples.cs) 准备登记原稿、存量和回填队列。[CapacityTraffic.cs](../../tests/k-spider-crawler-tests/CapacityTraffic.cs) 按同一计时起点投递和采样，退出前等待在途读写。[CapacityResults.cs](../../tests/k-spider-crawler-tests/CapacityResults.cs) 核对停机、渠道归属、重放与原文，完成后输出对账标记。普通 Live 使用小样本，显式负载只允许脚本创建的独立实例。测量方法与结果见 [measurements.md](measurements.md)「混合负载」「快讯窗口覆盖」。

### process PostgreSQL Live

[ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs) 在随机 schema 中依次加载业务和系统基线，验证晚提交、版本变化、退避、跨进程重放恢复、并发取单、拒写隔离、暂停与批内回滚。使用具备建 schema 权限的独立库，命令见 [dev-workflow.md](dev-workflow.md)「常用命令」。

[RowWritingLiveTests.cs](../../tests/k-spider-process-tests/RowWritingLiveTests.cs) 用触发器分别拒绝解析失败与成功记录的写入，对照两次拒写的 SQLSTATE、故障版本及心跳。另查末行跳过和重放清理失败后的整批回退与续做。离线的 [ArticleBatchProgressTests.cs](../../tests/k-spider-process-tests/ArticleBatchProgressTests.cs) 覆盖空批、跳过和编号回绕。

[ContinuityLiveTests.cs](../../tests/k-spider-process-tests/ContinuityLiveTests.cs) 使用同一测试角色和独立连接，在 pg_stat_activity 中确认两个重放都在等锁才解除阻塞。只统计本用例的连接，超时视为失败。

[ArticleQueueMatrix.sql](../../tests/ArticleQueueMatrix.sql) 构造数据库状态，正文为空字节，仅用于选取与统计。加工端 [ArticleQueueMatrixLiveTests.cs](../../tests/k-spider-process-tests/ArticleQueueMatrixLiveTests.cs) 直接给出期望编号，核对预筛、完整选取、三类轮转、空队列与全受锁心跳、重放等锁。管理端 [ArticleQueueMatrixLiveTests.cs](../../tests/k-spider-admin-tests/Live/ArticleQueueMatrixLiveTests.cs) 对同一批输入逐条核对巡检分类，再与预览和文章质量汇总对照。两端都可用 `FullyQualifiedName~QueueMatrix` 单独筛选。

### 管理端对账离线测试

以 `FullyQualifiedName~ReconciliationServiceTests` 运行整个类。[ReconciliationServiceTests.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.cs) 检查重派与放弃策略，[ReconciliationServiceTests.Paging.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Paging.cs) 检查扫描回绕与异常行隔离，[ReconciliationServiceTests.Ownership.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Ownership.cs) 核对派发身份与到期释放，[ReconciliationServiceTests.Probes.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Probes.cs) 通过受控应答检查并发和连续否认。[ReconciliationServiceTests.Harness.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Harness.cs) 每次构建独立依赖，不在用例之间保留服务状态。

### admin PostgreSQL Live

显式运行需注入独立 PostgreSQL 测试库的 `K_SPIDER_LIVE_DB`（Npgsql 连接串）。[LiveDatabase.cs](../../tests/k-spider-admin-tests/Live/LiveDatabase.cs) 在配置缺失时直接报告失败。默认门禁排除本组，发布演练见本文「发布演练」。整组使用 `dotnet test tests/k-spider-admin-tests/k-spider-admin-tests.csproj --filter "TestCategory=Live"`，单跑将筛选条件改为 `FullyQualifiedName~类名`。场景分文件仍使用同一测试类。

| 入口 | 初始化与前置条件 | 清理责任 |
| --- | --- | --- |
| [PostgresRepositoryLiveTests.cs](../../tests/k-spider-admin-tests/Live/PostgresRepositoryLiveTests.cs) | 调用方参照 [rehearsal.sh](../../scripts/lib/rehearsal.sh) 中创建临时数据库的步骤准备 DDL 和联调数据。[RepositoryFixture.cs](../../tests/k-spider-admin-tests/Live/RepositoryFixture.cs) 在当前搜索路径逐例检查所需表，定位指定分类下的渠道 | 测试恢复渠道原状态，删除自己写入的任务、渠道和分类。调用方回收外部夹具和数据库 |
| [ConsoleLiveTests.cs](../../tests/k-spider-admin-tests/Live/ConsoleLiveTests.cs) | 需要建 schema 权限和临时回环端口。每例在独立 schema 中加载业务与系统基线，启动关闭后台循环的 HTTP 宿主，场景自行写入数据 | 释放客户端并停止宿主，再由 LiveDatabase 关闭场景连接、删除本例 schema |
| [NodeRecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/NodeRecoveryLiveTests.cs) | 同样自建隔离表和临时端口，另建测试渠道、内存证书和独立 gRPC 流，手动驱动对账 | 释放流、客户端、宿主与证书后，沿用上述 schema 清理流程 |

直连仓储时，总览与原始数据用例还需指定渠道的资源和一条详情，用原始字节核对内容。暂停恢复和取消任务只需联调渠道。配置维护和手动重试自建分类、渠道和任务。重派、放弃仅使用 `sys_task`。[RepositoryFixtureLiveTests.cs](../../tests/k-spider-admin-tests/Live/RepositoryFixtureLiveTests.cs) 在隔离表中核对缺分类、其他分类同名和跨页查找。

控制台场景共用 `ConsoleLiveTests` 类名。单跑时使用方法名筛选，例如 `FullyQualifiedName~ConsoleLiveTests.CapacityIsShared` 会包含该方法的全部数据行。

- [ArticleSearchLiveTests.cs](../../tests/k-spider-admin-tests/Live/ArticleSearchLiveTests.cs) 检查检索取消、分页与短词匹配，[OperationsScanLiveTests.cs](../../tests/k-spider-admin-tests/Live/OperationsScanLiveTests.cs) 核对分组、连接池与告警，[WorkloadLiveTests.cs](../../tests/k-spider-admin-tests/Live/WorkloadLiveTests.cs) 保留调度容量与等待原因。
- [CommitLiveTests.cs](../../tests/k-spider-admin-tests/Live/CommitLiveTests.cs) 在本例 schema 中设置延迟触发器和唯一约束，分别从任务仓储、渠道仓储检查提交结果。
- [PageSnapshotLiveTests.cs](../../tests/k-spider-admin-tests/Live/PageSnapshotLiveTests.cs) 用表锁控制分页读取与并发提交的先后，另测原始资源和详情的排序。对照见 [measurements.md](measurements.md)「管理分页的快照与执行计划」。
- [OverviewLiveTests.cs](../../tests/k-spider-admin-tests/Live/OverviewLiveTests.cs) 核对只读总览、异常历史和大页码。[OperationsLiveTests.cs](../../tests/k-spider-admin-tests/Live/OperationsLiveTests.cs) 检查文章版本与保留期预览，[ReplayLiveTests.cs](../../tests/k-spider-admin-tests/Live/ReplayLiveTests.cs) 负责重放去重、分页和并发恢复。
- [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 验证调度进度、并发建单和手动重试竞争。离线 [ChannelScheduleEvaluatorTests.cs](../../tests/k-spider-admin-tests/ChannelScheduleEvaluatorTests.cs) 用同一组时刻对照调度和巡检。
- [TaskReasonLiveTests.cs](../../tests/k-spider-admin-tests/Live/TaskReasonLiveTests.cs) 用 `CancellationKeepsWritableReason` 和 `PushFailureAndAbandonmentKeepWritableReasons` 检查诊断文本入库、取消幂等与节点通知。文本处理边界见 [admin.md](../10-architecture/admin.md)「调度」。
- [DispatchDeliveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/DispatchDeliveryLiveTests.cs) 使用下行替身控制回执时机，真实任务服务执行换代与放弃。断连用例只终止本例触发器所在的回写连接。各入口的结果判据见 [admin.md](../10-architecture/admin.md)「调度」。
- [RetryCooldownLiveTests.cs](../../tests/k-spider-admin-tests/Live/RetryCooldownLiveTests.cs) 先持有目标节点的容量锁，通过 `pg_blocking_pids` 确认重派已排队，再改变连接能力、冷却或占用。[RedispatchContextTests.cs](../../tests/k-spider-admin-tests/RedispatchContextTests.cs) 离线检查快照解析、目录读取次数和主机选择。
- [ReconciliationLiveTests.cs](../../tests/k-spider-admin-tests/Live/ReconciliationLiveTests.cs) 覆盖对账续读和截止时间，[SchemaLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchemaLiveTests.cs) 验证启动前拒绝结构漂移。
- [MonitorLiveTests.cs](../../tests/k-spider-admin-tests/Live/MonitorLiveTests.cs) 检查队列压力和周期告警，[RecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/RecoveryLiveTests.cs) 核对故障版本和人工恢复条件。

节点恢复用例的应答故障由测试宿主拦截指定流的写入，旧流清理以服务端退出信号为准。验收边界见 [0011-node-access.md](../40-specs/0011-node-access.md)。

### v2 测试项目接入要求

测试项目落地时必须同时满足以下条件，否则视为“只在本机跑过”：

- 加入 `k-spider-dotnet.sln`，`dotnet build`、`dotnet format` 与 `dotnet test` 都能覆盖；
- 默认离线，Live 用例用 `TestCategory=Live` 标记并在门禁命令中排除；
- 夹具使用接口真实响应，登记来源与抓取时间，不含真实凭据；
- 每个用例独立准备状态，不依赖执行顺序或前一条用例的残留；
- 服务测试至少覆盖：状态机、写入模式、双键水位、异常边界、契约字段；
- 新增测试项目在同一次改动内更新本文与 [dev-workflow.md](dev-workflow.md)「常用命令」。

### 架构与契约守卫

`DdlContractTests` 比对业务基线与 [data-model.md](../10-architecture/data-model.md) 的模型清单。`SolutionLayoutTests` 同时核对项目目录在根 [README.md](../../README.md) 和本文的登记。各类测试范围以本文「测试分层」为准。
v2 的架构守卫与业务测试同仓同门禁，至少覆盖：

- **模块依赖方向**：admin / crawler / process 不引用彼此的内部实现，只依赖契约；
- **DDL 与文档**：DDL 幂等、COMMENT / CHECK 完整，且语义与 [data-model.md](../10-architecture/data-model.md) 的规则一致；
- **错误码 / 状态码**：新增错误码或状态必须同时登记权威文档与测试；
- **文档引用**：由 verify 的四检查承担，不在服务测试里重复实现。

守卫只断言“契约有没有被破坏”，不复制契约正文；判据仍以权威文档为准。

## 测试命名

- C# 测试沿用「被测对象 / 方法 + 场景」的 PascalCase 命名，例如 `PartitionEmptyList`、`GetJsonRoundTrip`；
  新服务测试落地后沿用同一风格；
- Playwright 用例用中文描述用户可见行为，例如「控制台骨架可渲染」；
- Vitest 用例沿用中文 `describe` / `it`，纯逻辑与组件测试的边界见本文「测试分层」。
- 一个用例只断言一个行为；失败信息要能区分期望与实际。

## 断言约定

- 断言**可观察行为**：状态码、错误码、字段、状态机与写入次数；不要断言中文文案、日志或实现细节；
- 失败路径要断言「没有发生写操作」或「状态未推进」，不能只断言返回错误；
- 不写同义反复的断言（例如 `Assert.True(result.IsSuccess)` 后又断言同一个布尔值）；
- 数据访问异常与数据本身失败分开断言：`KDbException` 不消耗业务重试次数；
- E2E 断言用户可见结果与路由，不用快照复述 DOM 结构；页面覆盖要求见
  [web.md](../10-architecture/web.md)「测试与守门」。

## 夹具

- 夹具使用接口真实响应，新增夹具必须登记来源与抓取时间；v1 夹具登记见
  [TestData/README.md](../../src/k-spider-test/TestData/README.md)。v2 复用已登记响应，跨服务夹具库见本文「待确认事项」；
- 夹具不得包含真实凭据、Cookie 或个人数据；
- Live 用例用 `TestCategory=Live` 标记，门禁命令显式排除。

## 测试隔离

- 控制台浏览器用例分别覆盖 [overview.spec.ts](../../web/tests/overview.spec.ts)（总览）、[channels.spec.ts](../../web/tests/channels.spec.ts)（渠道列表与窄屏导航）、[channel-detail.spec.ts](../../web/tests/channel-detail.spec.ts)（渠道详情）、[task-actions.spec.ts](../../web/tests/task-actions.spec.ts)（任务操作）和 [nodes.spec.ts](../../web/tests/nodes.spec.ts)（节点镜像）。只共享 [management.ts](../../web/tests/fixtures/management.ts) 的静态响应，每个页面单独注册请求拦截和计数。
- 运行保障浏览器用例按场景分组。[operations.spec.ts](../../web/tests/operations.spec.ts) 覆盖巡检与质量，[replay.spec.ts](../../web/tests/replay.spec.ts) 核对重放确认和回执，[recovery.spec.ts](../../web/tests/recovery.spec.ts) 覆盖作业、隔离与主机恢复，[article-reading.spec.ts](../../web/tests/article-reading.spec.ts) 核对阅读和筛选。只共享 [operations.ts](../../web/tests/fixtures/operations.ts) 中的静态响应，各用例独立设置请求拦截、计数与会话状态。
- 每条用例独立准备状态，不依赖执行顺序或前一条用例的残留；
- 宿主或仓储存在共享单例时，每个用例自建实例，避免跨用例污染；
- 时间、随机数等外部不确定性用可控替身；默认门禁不依赖真实网络与真实账号。

## 门禁边界

- 本地与 CI 的门禁边界、跳过开关见 [dev-workflow.md](dev-workflow.md)「脚本行为」；
- 新服务测试项目落地后，必须加入解决方案与门禁，不能只留在本机；
- v2 项目与只读归档的隔离由 [SolutionLayoutTests.cs](../../tests/k-spider-guards/SolutionLayoutTests.cs) 检查。本地全量校验增加 [check-legacy-map.mjs](../../scripts/check-legacy-map.mjs)，逐项比较 v1 非 Live 运行报告与 [legacy-tests.md](legacy-tests.md)，检查缺失、重复、参数行与 v2 目标。

## 验证闭环

1. 先确定测试层：领域规则、服务契约、接口集成、前端 E2E 或 Live；
2. 写失败用例（或先确认现有用例能复现问题）；
3. 实现修复或功能；
4. 跑对应测试，再跑 `./scripts/verify.sh`；
5. 交付说明列出命令与原始输出，以及未覆盖项。

## 契约与数据

- 后端契约测试以 DDL、REST/gRPC 契约和 [data-model.md](../10-architecture/data-model.md) 的规则为准；
- 前端真实后端用例由 `web/tests/live/` 承担，默认门禁排除；后端各服务的 PostgreSQL 测试见本文「测试分层」，
  同样按 `TestCategory=Live` 排除；
- 文档与技能检查不依赖网络，可在离线环境运行。

## 配置与凭据

- 测试所需的环境变量、数据库连接与凭据由本地或 CI 注入，不写入仓库；
- Live 用例默认不读取生产凭据。

## 不允许的做法

- 删除用例、加跳过标记或注释断言来让构建变绿 —— 判据见 [AGENTS.md](../../AGENTS.md) 红线 1；
- 把真实凭据、生产地址或不可控网络依赖带进默认门禁；Live 用例显式排除；
- 用覆盖率数字代替关键不变式与契约覆盖；
- 集成测试断言易漂移的文案，而不是稳定的状态码 / 错误码 / 字段。

## 待确认事项

- 不同服务是否需要统一的测试夹具库。
- 组件测试的覆盖率目标与页面 E2E 的边界；
- 未来需外部环境的 Live 用例如何触发和提供凭据。现有隔离工作流与实站授权分别见本文「发布演练」和「四站小批量实测」。
- CI 缓存与耗时调优（ADR 0007 的后续观察项）。

## 相关文档

- [dev-workflow.md](dev-workflow.md)：命令、端口与脚本行为；
- [add-a-feature.md](add-a-feature.md)：改动时如何补测试；
- [data-model.md](../10-architecture/data-model.md)、[distributed.md](../10-architecture/distributed.md)：数据与调度契约；
- [definition-of-done.md](../50-ai/definition-of-done.md)：交付前自检。
