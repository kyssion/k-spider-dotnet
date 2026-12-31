# 路线图

> 状态：持续更新
> 最后更新：2026-12-31

本机阶段记录见 [measurements.md](../30-guides/measurements.md)「按来源的存储与恢复」（M21.13）、「格隆汇补读预算」（M22.8）和「多客户端检索与日期预留」（M23.7）。
模块落地状态见根 [README.md](../../README.md)。本文按优先级安排工作，里程碑编号保留历史顺序。

## 近期优先级

本轮内部维护见本文「M29 · 任务操作与重放核对」。发版、检索和来源扩展仍按各自优先级安排。

### 候选版收尾（发版前 P0）

- [ ] 核对同一提交的日常 CI 与 Linux x64 演练，记录运行链接。旧提交和未提交候选版的结果仅作各自范围内的证据。

本机候选包记录见 [testing.md](../30-guides/testing.md)「发布演练」。包内容变化后需重新构建和验收。

### M23 · 文章质量与阅读（P1）

- [ ] M23.8 仅在隔离客户端模拟暂借空闲的单日名额，比较单日查询稀疏、突发和后到时的最长等待、宽日期完成数及取消后的名额归还。正式索引见 [data-model.md](../10-architecture/data-model.md)「待确认事项」。

扩大检索并发前复测 [issue-tracker.md](issue-tracker.md) #73。

### M22 · 来源扩展（P2）

- [ ] M22.9 仅在离线模型中加入翻页中断、旧键不可见及游标不前进，比较按预算停止与下轮续读的请求开销、漏稿和首次可见延迟。调整实际调度、增加告警、扩大采集窗口或改变断点语义前另行确认。

复测依据见 [issue-tracker.md](issue-tracker.md) #76。M3 其余来源的通用策略和异常页面识别随接入需求推进。

## M13 · 按站授权

- [ ] M13.6b 目标为四站全部通过。受限站点按 [issue-tracker.md](issue-tracker.md) #26 核实授权与入口后再按站复测，见 [testing.md](../30-guides/testing.md)「四站小批量实测」。按项目所有者决定暂缓 24 小时长测。

## M17 · 正式部署与灾难恢复

生产事项暂缓，恢复部署计划时列为上线前 P0。未验收的生产要求见 [0025-scheduled-recovery.md](../40-specs/0025-scheduled-recovery.md)「验收标准」。隔离环境的升级、回退与恢复记录见 [testing.md](../30-guides/testing.md)「指定 Linux 测试机」。

- [ ] M17.2 部署方确认生产环境及恢复目标，见 [dev-workflow.md](../30-guides/dev-workflow.md)「生产环境待确认清单」A–D。
- [ ] M17.4b 按清单 E 验证故障和恢复两次通知，保留送达与值守确认记录。
- [ ] M17.7 按获准范围完成生产恢复演练，留存实测损失窗口、恢复耗时与业务核对结果，逐项对照 M17.2 的目标。

## M24 · 分析（P3，暂缓）

待明确分析问题、数据口径与使用者后再评估立项。

## M29 · 任务操作与重放核对

### M28 后复查

2026-12-31，以 `b6cf482` 为基线。结论是保留管理、采集、加工三个部署单元和现有 gRPC 契约项目。本轮影响操作结果的缺陷集中在两个地方。任务状态变更受诊断文本影响，浏览器的确认窗口则可能继续使用失效的操作依据。优先级按能否使操作失败、确认内容能否与实际写入对应、能否从测试中定位故障排列。复现实验及原始差异见 [issue-tracker.md](issue-tracker.md) #109–112。

沿用本文「评审基线」的物理行口径。用 Roslyn 统计方法声明和文件级显式 `using`，方法跨度包含 SQL。TypeScript 语法树统计相对导入、再导出及字面量动态导入，按有向文件对去重。下面的依赖数字不包含依赖注入解析、配置、数据库和运行时请求。逐层追踪了建单、重派、取消、发现、回填、加工、重放、巡检和页面写入的代表路径。方法数和文件长度只用来定位阅读成本，归档代码仅核对隔离和过渡测试。

| 范围 | 复查证据 | 判断与取舍 |
| --- | --- | --- |
| 可读性 | v2 生产代码 166 个 C# 文件、14,588 行、634 个方法，跨度至少 60 行的有 11 个，比 M28 起点少 1 个。[AdminServiceCollectionExtensions.cs](../../src/k-spider-admin/Hosting/AdminServiceCollectionExtensions.cs) 的注册方法 109 行，主要按顺序装配。相比之下，[ConfigurationService.cs](../../src/k-spider-admin/Scheduler/ConfigurationService.cs) 的 `SaveChannelAsync` 在 41 行里切换输入、调度、历史编码和目录角色四种判断 | 保留集中注册。配置规则若继续变化，先用 [ConfigurationApiTests.cs](../../tests/k-spider-admin-tests/ConfigurationApiTests.cs) 锁定历史编码沿用、同码详情和新选角色，再单独提取目录判断。不能把目录检查移进页面后省掉服务端复核 |
| 管理与调度 | admin 116 个文件、9,861 行。Tasks → Repository 有 5 条显式引用，反向 4 条。另有 [PostgresOperationsRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresOperationsRepository.cs) 直接限定 `Tasks.TaskDetail`，不会计入显式引用。[PostgresTaskTransitions.cs](../../src/k-spider-admin/Repository/Postgres/PostgresTaskTransitions.cs) 在构造条件更新时还要查询节点目录、判断执行能力和历史回填 | 维护成本集中在跨层取值的时机。保留 [TaskStatusSql.cs](../../src/k-spider-admin/Repository/Postgres/TaskStatusSql.cs) 从状态机取值、[DispatchDelivery.cs](../../src/k-spider-admin/Tasks/DispatchDelivery.cs) 按原令牌回写。先划清能力快照与数据库复核的职责，不另建一套任务模型 |
| 采集 | crawler 34 个文件、3,034 行。Adapter → Parser 显式引用从 2 降至 0，反向仍为 5。[RoundEngine.cs](../../src/k-spider-crawler/Engine/RoundEngine.cs) 的列表中断会保留补记失败前的异常，详情失败和归还资源分支还在 `catch` 内直接等待仓储写入 | 保留解析器绑定和每次派发独立的 [DiscoveryWindow.cs](../../src/k-spider-crawler/Engine/DiscoveryWindow.cs)。检查故障处理本身失败时能否诊断。主机许可、派发权和资源状态各有检查时机，不能合并成一次预检 |
| 加工、契约与共享源码 | process 8 个文件、927 行，gRPC 3 个文件、308 行，5 个链接文件共 458 行。[ArticleInputs.cs](../../src/ArticleInputs.cs) 已统一候选条件。[ArticleRepository.cs](../../src/k-spider-process/ArticleRepository.cs) 在逐行写入、批次收尾和提交后报告之间共享可变进度，其中 `Writing` 的清空时机决定拒写归属 | 保留 [ArticleCycle.cs](../../src/k-spider-process/ArticleCycle.cs) 的独立事务和 [ArticleReplay.cs](../../src/k-spider-process/ArticleReplay.cs) 的作业行锁。优先让写入结果和失败归属能单独测试。来源规则仍由 [ChannelExecution.cs](../../src/k-spider-grpc/ChannelExecution.cs) 校验，链接编译方由 [SolutionLayoutTests.cs](../../tests/k-spider-guards/SolutionLayoutTests.cs) 核对 |
| 前端 | 94 个生产 TS/TSX 文件、9,190 行。导入边从 409 增至 434，排除显式纯类型引用后从 362 增至 385，均未检出环。跨功能两条边均指向 [Reader.tsx](../../web/src/features/raw-data/Reader.tsx)。[ArticlesPage.tsx](../../web/src/pages/ArticlesPage.tsx) 的 `ArticleResults` 仍有 221 行。[JobPanel.tsx](../../web/src/features/operations/JobPanel.tsx) 每次刷新可以看到新游标，恢复窗口却只读打开时的对象 | 保留查询缓存与页面导航分工。重放确认应当能作废，不能静默替换成新的确认对象。文章跨页请求和阅读位置一起维护，先拆展示。原文阅读器依赖方向清楚，暂不移动 |
| 测试与交付 | v2 测试 133 个 C# 文件、18,031 行，前端测试及辅助代码 61 个文件、6,172 行。核对三份 DDL、三个服务单元、26 个脚本目录文件及两条工作流。[ci.yml](../../.github/workflows/ci.yml) 排除 Live，[release-rehearsal.yml](../../.github/workflows/release-rehearsal.yml) 单独运行 Linux 包和恢复演练 | 文本边界与操作确认要进日常校验。行锁、提交可见性、浏览器连接真实后台另做 Live。发版前 P0、检索 #73、快讯 #76、站点授权 #26 和正式部署仍按本文原有条目推进，不以本轮本机结果替代 |

### M29 优先级与验收

内部维护按下表分批，每两项独立验收。M29.1–8 已完成，下一批处理工具链审计和管理端仓储测试拆分。M29.7–8 来自静态复查，尚无对应线上故障结论。前端每批均需对照十条路由和全包预算。

| M29 进度与优先级 | 证据与切入点 | 实施边界 | 验收对照 |
| --- | --- | --- | --- |
| 已完成 M29.1 · P1 | #109，诊断文本使任务取消失败 | [AdminTaskService.cs](../../src/k-spider-admin/Tasks/AdminTaskService.cs) 统一处理三种状态迁移的原因，见 [admin.md](../10-architecture/admin.md)「调度」 | 边界内外的单码元、代理对和空字符。读回终态、原因和派发身份，重复取消只通知一次，互斥正确释放 |
| 已完成 M29.2 · P1 | #110，任务重试冲突后原确认未撤下 | [taskActions.ts](../../web/src/features/tasks/taskActions.ts) 同时约束按钮与提交，见 [web.md](../10-architecture/web.md)「数据请求与缓存」 | 从列表和详情进入，覆盖原状态再次失败、转运行、取消冲突和推送失败。按实际请求方法、路径和次数验收 |
| 已完成 M29.3 · P1 | #111，重放确认未跟随作业轮询失效 | [JobPanel.tsx](../../web/src/features/operations/JobPanel.tsx) 绑定当前列表和打开时的作业版本，见 [web.md](../10-architecture/web.md)「数据请求与缓存」 | [recovery-conflicts.spec.ts](../../web/tests/recovery-conflicts.spec.ts) 对照行序、游标、范围、微秒换版、转排队、消失及读取失败。重新核对后只提交一次，保留写错误与历史导航语义 |
| 已完成 M29.4 · P1 | #112，重放范围或游标超出安全整数范围 | [operations.ts](../../web/src/api/endpoints/operations.ts) 在读取作业时决定能否生成恢复目标，局部异常不阻断整页 | [identifiers.test.ts](../../web/src/api/identifiers.test.ts) 与浏览器使用原始 JSON，对照零游标、非一起点、安全上界及加一溢出。核对同页正常行、增量记录、请求次数与库内区间 |
| 已完成 M29.5 · P2 | #113，等锁期间节点能力变化，任务仓储依赖完整在线目录 | [RedispatchContext.cs](../../src/k-spider-admin/Tasks/RedispatchContext.cs) 分开冻结任务解析和目标能力读取，条件更新仍由仓储负责。实现边界见 [admin.md](../10-architecture/admin.md)「调度」 | 按重派入口和写入方式检查目录读取次数，持锁对照节点重连、同域与异域、容量和冷却。核对原行、派发令牌、计数及互斥归属 |
| 已完成 M29.6 · P2 | #114，详情计罚、归还或推迟失败会遮蔽首因 | [RoundEngine.cs](../../src/k-spider-crawler/Engine/RoundEngine.cs) 独立处理详情失败后的状态登记，沿用原有双异常类型和脱敏日志，见 [crawler.md](../10-architecture/crawler.md)「数据访问」 | 对照 HTTP、解析、主机等待、缺域名与缺适配器。核对两侧类型、登记 SQLSTATE、队列位置、请求次数和内容计数，取消与换代保持原分类 |
| 已完成 M29.7 · P2 | [ArticleRepository.cs](../../src/k-spider-process/ArticleRepository.cs) 原先把解析、写入、隔离及计数集中在一个循环中 | 批次仍管理事务、作业推进与心跳。逐篇写入与记账边界见 [process.md](../10-architecture/process.md)，正常写入不增加往返 | 覆盖跳过、解析失败、增量拒写、重放写入失败和清理失败。比较首个拒写、隔离条数、故障详情编号及版本。提交未确认时不得报告隔离成功 |
| 已完成 M29.8 · P2 | 文章页面原先同时维护筛选、表格、跨页导航和异步失效，体积对照见 [web.md](../10-architecture/web.md)「全包体积优化」 | 筛选与结果独立展示，复用时间列。跨页请求、历史位置和过期响应由同一个调用方管理，保持按需加载 | [article-navigation.spec.ts](../../web/tests/article-navigation.spec.ts) 覆盖回退、迟到响应和空页，另查窄屏、键盘、原文与重放目标。以此项起点为准，全包 JS gzip 不增加，不放宽预算 |
| 待办 M29.9 · P2 | 开发工具链审计 #101 | 只处理受影响的传递依赖与覆盖范围，不升级无关框架，具体版本见问题追踪 | 用冻结锁文件安装，复测中等级别审计、ESLint、构建和浏览器门禁，核对生产依赖差异 |
| 待办 M29.10 · P3 | [PostgresRepositoryLiveTests.cs](../../tests/k-spider-admin-tests/Live/PostgresRepositoryLiveTests.cs) 432 行，同一入口包含原文、分类、启停、任务迁移和并发重试 | 以测试行为分组，保留同一隔离库生命周期。只共享建库和必要种子，不把状态预期移入夹具 | 拆分前后按完整测试名与数据行对照 TRX，分组运行和整组运行结果相同。检查锁竞争、失败清理和残留 schema |

### M29 回归与回退

基线增加四条 HTTP 取消用例，两条失败，两条边界对照通过。浏览器的两个同状态冲突用例均失败。修复后，管理端任务定向 19 项、隔离库管理端 Live 148 项通过。任务重试、操作和写冲突 19 个浏览器场景重复三轮均通过。当前构建另连真实管理端，含演练文章的 9 项浏览器 Live 通过。这些集合有重叠。分层运行入口见 [testing.md](../30-guides/testing.md)。首批可分别回退原因处理和确认判断，保留回归用例，无数据迁移。

第二批在 `79b96dd` 上先跑 8 个新增浏览器场景，7 个失败，仅行序变化的对照通过。加入自动重试后，首轮组合回归暴露后退时失效提示被写回新位置。[useListParams.ts](../../web/src/lib/useListParams.ts) 修正后，作业恢复、运行保障、重放与文章编号共 32 个浏览器场景连续三轮通过。编号、类名合并和导航定向测试 55 项，隔离库管理端 Live 148 项，含演练文章的浏览器 Live 9 项通过。另用真实管理端复现实验，结果见 [issue-tracker.md](issue-tracker.md) #111–112。回退时同步还原作业读取、选择和对话框，保留回归测试，无需迁移数据。

M29.5 的管理端定向测试 28 项、隔离库管理端 Live 154 项通过，两组有重叠。回退时一并还原任务上下文、仓储参数构造和服务注册，沿用原数据库与派发协议。

M29.6 在旧实现上先跑六个场景，五项失败，缺适配器的单异常对照通过。修复后加上登记中的取消和换代，详情八项与 M29.5 的六项锁竞争用例连续三轮通过。回退时可独立还原详情登记分支，保留故障注入与日志断言。

M29.7 在 `c932dab` 上运行原有 40 项加工 Live 和新增 3 项，拆分后 43 项全部通过，按 TRX 核对原用例名称和结果无差异。加工离线 56 项通过。回退时还原仓储与两份内部类型文件，保留数据库用例，离线计数测试随类型一起回退。

M29.8 的列表、查询、编号与列展示定向测试 63 项通过。文章导航、阅读、编号与重放 20 个浏览器场景连续三轮通过。新加工程序写入三篇演练文章，真实管理端浏览器 Live 9 项通过。回退时一起还原页面、展示函数、抽屉和共用时间列的调用点，保留浏览器回归。

M29.3 只处理页面已经观察到的变化。最后一次读取到提交之间仍可能发生换代。[PostgresArticleRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresArticleRepository.cs) 的 `ResumeAsync` 只检查编号、类型和暂停状态。若要由服务端核对预期版本，先按 [change-protocol.md](../50-ai/change-protocol.md) 确认契约。后续每项单独对照起点，出现语义差异时回退该项实现及调用点，测试与复现记录保留。

## M28 · 恢复确认与故障诊断

### M27 后复查

2026-12-31，基线 `d811177`。建议保留三个后端部署单元、gRPC 契约项目和前端按功能组织的目录。首要风险集中在两个交接处。浏览器把地址、当前结果和确认对象分开保存，某一项变化后其余项可能继续有效。仓储在处理首次故障时还会发起第二次写入，外围只保留最后一次抛出的异常。本轮复现见 [issue-tracker.md](issue-tracker.md) #104–108。其余条目是静态审查发现的维护风险，尚无线上事故结论。

按本文「评审基线」从 Git 取数。Roslyn 统计 C# 方法声明的起止行和文件级显式 `using`，按项目内一级命名空间归组。TypeScript 语法树统计相对路径的导入、再导出和字面量动态导入，同一对文件同方向去重。检查入口到写入、恢复和查询的代表性调用链。数量不表示运行时调用频率、测试覆盖率或缺陷密度。归档仅核对项目隔离和过渡测试。

| 范围 | 代码证据与判断 | 需要保留的边界 |
| --- | --- | --- |
| v2 后端 | 164 个 C# 文件、14,490 行、626 个方法，12 个至少 60 行。与上轮起点相比，文件增加 7 个，长方法减少 2 个。[AdminServiceCollectionExtensions.cs](../../src/k-spider-admin/Hosting/AdminServiceCollectionExtensions.cs) 的 109 行依赖注册可以顺序阅读。[ConfigurationService.cs](../../src/k-spider-admin/Scheduler/ConfigurationService.cs) 的 `SaveChannelAsync` 只有 41 行，却要同时判断输入、旧配置兼容和新编码角色 | 注册保持集中。渠道校验下一次变化时先固定旧编码与新选编码的差异，保留仓储事务内的分类和版本复核 |
| 管理端 | 115 个文件、9,854 行。Repository → Tasks 有 4 条显式引用，反向 5 条。[TaskStatusSql.cs](../../src/k-spider-admin/Repository/Postgres/TaskStatusSql.cs) 取状态判据，任务服务依赖仓储模型与接口。新建、人工重试和对账重派还分别处理下行与回写 | 这是同项目的命名空间互引。保留状态机作为唯一判据，避免在 SQL 旁另建状态枚举。先核对同一代次的发送结果，再考虑移动类型 |
| 采集端 | 33 个文件、2,980 行。Adapter → Parser 有 2 条显式引用，反向 5 条。[WebAdapters.cs](../../src/k-spider-crawler/Adapter/WebAdapters.cs) 在特性中引用具体解析器的编码，解析器又使用适配器声明。[AdapterRegistry.cs](../../src/k-spider-crawler/Adapter/AdapterRegistry.cs) 的 `Create` 用 70 行完成扫描、角色校验与绑定 | 目录先完整校验再发布。保留任务锁、资源归属和主机许可三种独立检查。列表失败页在另一笔事务中补记，和详情保存点有不同的提交边界 |
| 加工与共享源码 | 加工 8 个文件、924 行，契约 3 个文件、308 行。两者均无 60 行以上的方法。五份链接源码共 424 行，编译关系见 [SolutionLayoutTests.cs](../../tests/k-spider-guards/SolutionLayoutTests.cs)。[ArticleQueue.cs](../../src/k-spider-process/ArticleQueue.cs) 有预筛、加锁、锁后复核与心跳统计四个观察点，局部阅读看不出候选范围是否相同 | 保留 [ArticleInputs.cs](../../src/ArticleInputs.cs) 的输入判据和 [ArticleCycle.cs](../../src/k-spider-process/ArticleCycle.cs) 的分批提交。兼容性核对仍由 [ChannelExecution.cs](../../src/k-spider-grpc/ChannelExecution.cs) 与 [AdapterRules.cs](../../src/k-spider-grpc/AdapterRules.cs) 负责，不把服务实体放进契约项目 |
| 控制台 | 89 个 TS/TSX 文件、9,027 行。依赖边从 392 增至 409，剔除显式纯类型引用后 362 条，两组均未检出环。跨功能的两条边都指向 [Reader.tsx](../../web/src/features/raw-data/Reader.tsx)。任务、文章、采集字段主函数分别有 221、214、205 行。高风险逻辑在历史导航、选中项和异步响应之间 | 保留 [client.ts](../../web/src/api/client.ts) 与查询缓存分工。先按用户可见的业务范围验证交互。复用原文阅读器无需另建公共组件库。全包余量见 [web.md](../10-architecture/web.md)「全包体积优化」 |
| 测试与交付 | v2 测试 121 个 C# 文件、17,105 行，前端测试及辅助代码 56 个文件、5,602 行。另核对三份 DDL、脚本目录的 26 个文件、部署配置与两条工作流。[ci.yml](../../.github/workflows/ci.yml) 执行日常校验，[release-rehearsal.yml](../../.github/workflows/release-rehearsal.yml) 单独验证打包和演练 | 事务隔离、提交可见性和进程重启仍用 PostgreSQL Live 验证。同一提交的发版证据、长测、实站、检索与漏稿实验继续见本文「近期优先级」。开发依赖更新作为独立 P2 跟踪，见 [issue-tracker.md](issue-tracker.md) #101 |

### M28 优先级与验收

先消除可复现的错误操作和诊断丢失，再按调用链收拢规则，最后整理测试。每一项可以单独验证和回退。新增前端交互时同步做 M28.9 的体积对照，必要时先做其中的去重。

| M28 进度与优先级 | 复现或代码证据 | 实施范围 | 必须通过的对照 |
| --- | --- | --- | --- |
| 已完成 M28.1 · P1 | #104，运行保障页沿用过期的恢复确认 | [web.md](../10-architecture/web.md)「数据请求与缓存」。只处理恢复，不改新建重放的幂等重试 | 409、404、回执中断和重读失败后旧按钮不可提交。核对新游标或编号后只写一次。历史往返不复活确认 |
| 已完成 M28.2 · P1 | #105，存储拒写后的登记异常覆盖首因 | [TransactionRecovery.cs](../../src/TransactionRecovery.cs) 分开保存点回滚与登记异常，见 [system-overview.md](../10-architecture/system-overview.md)「事务故障」 | 注入不同 SQLSTATE，核对异常链和日志、整笔回滚、未命中资源、首次有效重试次数。对照原有取消、回滚失联和提交异常用例 |
| 已完成 M28.3 · P1 | #106，[ChannelsPage.tsx](../../web/src/pages/ChannelsPage.tsx) 和 [RawDataPage.tsx](../../web/src/pages/RawDataPage.tsx) 曾丢失筛选条件 | 在挂载列表前通过 [listParams.ts](../../web/src/lib/listParams.ts) 校验范围，查询编号与可编辑的主键分开。保留普通页码回退 | 覆盖非数字、零、超出 JS 安全范围的合法长整数、越界值、非法布尔值和合法的 `false`。不得扩大查询范围或显示过期写入口。重置及历史往返核对实际请求 |
| 已完成 M28.4 · P1 | #107，[ArticlesPage.tsx](../../web/src/pages/ArticlesPage.tsx) 曾保留旧范围的选中项 | 按阅读位置管理抽屉和翻页请求，见 [web.md](../10-architecture/web.md)「阅读和快讯入口」 | 空结果回退、A→B→A、延迟成功或失败、错页和关闭抽屉后都不串稿、不改新地址。正常上下篇保留筛选，核对原文和重放的详情编号 |
| 已完成 M28.5 · P2 | #108，列表中断后补记失败遮蔽了原始异常 | [RoundEngine.cs](../../src/k-spider-crawler/Engine/RoundEngine.cs) 分开保存中断原因和补记故障。独立事务复核见 [crawler.md](../10-architecture/crawler.md)「持续采集和回填」 | 对照读取、解析、明确回滚及提交未知。检查两侧诊断、已提交页、失败页、内容计罚和请求次数。等待写入时取消或换代不得污染进度 |
| 已完成 M28.6 · P2 | 建单、手动重试和对账重派曾分别发包并回写 | [DispatchDelivery.cs](../../src/k-spider-admin/Tasks/DispatchDelivery.cs) 统一发送和按原令牌回写。各入口保留选点、互斥与结果解释，差异见 [admin.md](../10-architecture/admin.md)「调度」 | 对照下行失败、节点抢先接手、回写失联、放弃与新代先提交。逐入口检查发送次数、状态、令牌和通知，锁顺序不变 |
| 已完成 M28.7 · P2 | 适配器声明和解析器实现双向引用，新增来源需穿过扫描与绑定两层判断 | 将声明收集与角色校验移至 [AdapterDeclarations.cs](../../src/k-spider-crawler/Adapter/AdapterDeclarations.cs)，全部绑定成功后再发布不可变目录。适配器与解析器共用编码，详情地址和正文验证使用同一绑定，见 [crawler.md](../10-architecture/crawler.md)「代码注册与同步」 | 乱序、重码、缺实现、角色反填与保留编码冒用都按原规则处理。[AdapterBindingTests.cs](../../tests/k-spider-crawler-tests/AdapterBindingTests.cs) 逐项对照目录顺序、元数据和节点能力，失败不发布半份目录 |
| 已完成 M28.8 · P2 | 加工队列的快速预筛、完整判定和监控统计可能随解析器升级分歧 | [ArticleInputs.cs](../../src/ArticleInputs.cs) 统一结果是否过期及失败是否到期的判断。加工预筛、完整选取和巡检仍各用原查询，对照见 [testing.md](../30-guides/testing.md)「process PostgreSQL Live」 | 覆盖同主机多格式、换版、到期、隔离与全部受锁。核对候选编号、三类待办、空队列标记、心跳及执行计划，保持重放不跳锁 |
| 已完成 M28.9 · P2 | [TasksPage.tsx](../../web/src/pages/TasksPage.tsx) 原来同时组织筛选、列、选中项和重试反馈，全包 JS 余量较小 | 页面保留查询范围、选中项与导航。任务列、操作展示和主机核对分开，复用状态与时间列。测量见 [web.md](../10-architecture/web.md)「全包体积优化」 | 对照十条路由和全包原始、gzip 字节，目标不增加全包 gzip。窄屏、键盘、冲突重读、回退与重新派发反馈均保持可用 |
| 已完成 M28.10 · P3 | [ReconciliationServiceTests.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.cs) 原有 545 行，混合策略、分页、探测与测试替身 | 离线对账按行为拆分，独立维护夹具。控制台 Live 也拆出文章检索和巡检，保留调度负载。分组入口见 [testing.md](../30-guides/testing.md)「管理端对账离线测试」和「admin PostgreSQL Live」 | 对照前后测试发现清单、数据行和断言，分组、整组均可运行。保持门禁收集范围与 v1 逐例对照 |

### M28 回归与回退

首批先在基线上运行新增用例。[recovery-conflicts.spec.ts](../../web/tests/recovery-conflicts.spec.ts) 六例失败，详情、增量和重放三条路径均丢失首因。修复后增加资源归还失败的对照，四项 PostgreSQL 定向用例均通过。Chromium 对恢复冲突、原有恢复和新建重放三组测试各跑三轮，48 项通过。另用当前构建连接隔离管理端，含演练文章的八项浏览器 Live 通过。浏览器与数据库的验收入口分别见 [0015-recovery.md](../40-specs/0015-recovery.md) 和 [0019-crawl-recovery.md](../40-specs/0019-crawl-recovery.md)。每批执行 [testing.md](../30-guides/testing.md) 的当前门禁，受影响的事务和浏览器另跑对应 Live。

第二批在 `aad33c5` 上运行首组 11 个浏览器场景，10 个失败，关闭后迟到成功的对照通过。补齐空值和重复键后，连同原有阅读、渠道、任务和恢复测试共 45 项，重复三轮均通过。隔离库的 112 项管理端 Live 与 9 项浏览器 Live 通过。构建对照见 [web.md](../10-architecture/web.md)「全包体积优化」。回退时将共享导航与使用方一并恢复，保留回归用例，无需改动后端。

第三批在 `7c5d2e4` 上复现四种补记覆盖首因的情况，修复后连同行锁竞争、原有分页、节点收尾和详情拒写共 24 项通过。[DispatchDeliveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/DispatchDeliveryLiveTests.cs) 的 30 组对照在提取公共步骤前后均通过。两项可独立回退。采集端恢复原有补记调用，管理端将共享步骤与三个调用点一并恢复，均保留回归测试，无需迁移数据。

第四批以 `3e64a1b` 为基线。适配器拆分前后 59 项定向用例均通过。先用 24 条输入核对加工和巡检，再提取共同条件，前后 5 项 Live 对照均通过。执行计划见 [measurements.md](../30-guides/measurements.md)「加工候选与巡检计划对照」。可分别回退采集端声明、目录与调用点，或将加工和管理端的共用条件还原到各条 SQL，均无需迁移数据。

第五批以 `22fb2fc` 为基线。[diagnostics.spec.ts](../../web/tests/diagnostics.spec.ts) 在原版观察到核对主机时额外加载数据页脚本。拆分后，任务与诊断 24 个场景连续三轮通过，真实管理端浏览器 9 项通过。管理端拆分前后按完整类名、方法和数据行比对 TRX，离线 189 项与 Live 143 项分别一致。七组独立运行的 54 项与整组相符，逐段核对保留 36 个数据行标记和 150 处断言。前端可单独还原列、操作与快照请求，测试可按原类合并文件，均无需迁移数据。

仍有一个跨窗口限制。[PostgresArticleRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresArticleRepository.cs) 恢复时检查作业编号、类型和暂停状态。如果首次提交前作业已在另一窗口恢复又再次暂停，现有请求无法指定预期游标。先用轮询换版场景评估提示和确认失效，修改接口前另行确认。首批两项可以分别撤回页面与事务辅助代码，保留回归用例定位问题，无数据库迁移。

## M27 · 操作归属与故障隔离

### M26 后复查

2026-12-30 以 `a130940` 为基线。保留 [system-overview.md](../10-architecture/system-overview.md)「模块」的三个后端部署单元和现有 gRPC 契约项目。当前最容易出错的是一次操作跨越两次观察时，代码仍在使用第一次看到的对象。数据库换代与浏览器回退分别有可复现的失败样例，见 [issue-tracker.md](issue-tracker.md) #97–99。其余项目列出代码证据和验证办法，未推断线上事故。

沿用本文「评审基线」的物理行口径，对 Git 跟踪的 C#、TS 和 TSX 源码做静态扫描。后端用 SDK 所带 Roslyn 统计方法声明和项目内一级命名空间的显式 `using`，前端用 TypeScript 语法树追踪相对路径导入、再导出和字面量动态导入，包含类型引用。抽查从入口到写入及故障恢复的调用链。文件数、方法行数和依赖边用于定位，不能据此判断运行时调用频率或测试覆盖率。

| 范围 | 基线与判断 | 优先保留的边界 |
| --- | --- | --- |
| 后端整体 | 157 个文件、14,259 行。四个项目中至少 60 行的方法分别为管理端 8 个、采集端 6 个、加工端和契约端各 0 个。[AdminServiceCollectionExtensions.cs](../../src/k-spider-admin/Hosting/AdminServiceCollectionExtensions.cs) 的 106 行注册可以顺序阅读，拆分收益有限 | 三个服务的实体保持独立。四个链接源文件按路径只计一次，编译方由 [SolutionLayoutTests.cs](../../tests/k-spider-guards/SolutionLayoutTests.cs) 核对 |
| 管理端 | 113 个文件、9,766 行。仓储仍通过调度选项引用 Scheduler，通过状态及节点能力引用 Tasks，两个模块又都使用仓储。巡检、调度与对账还通过 SQL 中的状态集合耦合 | 选点做预判，事务内按渠道、节点的顺序锁后复核。每次只下移一项纯规则，保留状态机作为迁移依据 |
| 采集端 | 30 个文件、2,929 行。适配器和解析器、渠道和解析器双向引用。[ChannelRound.cs](../../src/k-spider-crawler/Channel/ChannelRound.cs) 同时包含窗口键和按类型创建解析器的绑定逻辑 | 保留资源快照、派发归属和主机许可的独立检查。新来源应当能分别核对编码、角色、解析和写入 |
| 加工与共享判据 | 加工端 7 个文件、870 行，契约端 3 个文件、308 行，链接源码 386 行。主要复杂度在 [ArticleQueue.cs](../../src/k-spider-process/ArticleQueue.cs) 的候选筛选和锁后重读，以及增量与重放的独立提交 | 复用 [ArticleInputs.cs](../../src/ArticleInputs.cs) 与 [DetailInputs.cs](../../src/DetailInputs.cs) 的输入判据。每次改变快筛条件都要与完整判定对照，不能只看相同主机 |
| 前端 | 85 个文件、8,995 行，392 条去重有向边，未发现文件环。跨功能的两条边都复用 [Reader.tsx](../../web/src/features/raw-data/Reader.tsx)。[RawDataPage.tsx](../../web/src/pages/RawDataPage.tsx) 直接引用 17 个文件，筛选和导航已分开。更应检查操作状态的生存期 | HTTP 统一经 [client.ts](../../web/src/api/client.ts)。地址决定查询范围，确认窗口和写入回执需绑定同一目标。体积基准见 [web.md](../10-architecture/web.md)「全包体积优化」 |
| 回归和交付 | v2 测试 111 个 C# 文件、15,923 行，前端测试及辅助代码 49 个文件、5,185 行。核对三份 DDL、构建配置、脚本和两条 CI 工作流。日常门禁覆盖离线行为，行锁竞争和真实连接仍需要独立演练 | 保留 v1 隔离和逐例对照。Live 要区分需要预置数据的场景与自行建表的场景。发布切换、实站、生产恢复分别按本文「近期优先级」推进 |

### 分批优化与验收

P1 先解决错误通知与错误写入对象，再核对写入冲突和故障证据。P2 先固定跨模块判据，再按责任拆分。P3 处理测试组织与交付成本。编号是建议执行顺序，同一优先级的独立项可以单独回退。

| 进度与优先级 | 位置与风险 | 改动边界 | 验收条件 |
| --- | --- | --- | --- |
| 已完成 M27.1 · P1 | [AdminTaskService.cs](../../src/k-spider-admin/Tasks/AdminTaskService.cs) 取消预读和更新之间发生重派，通知使用了旧节点和令牌 | 保持按任务编号取消，终态通知依照已提交的归属，见 [admin.md](../10-architecture/admin.md)「调度」 | 强制重派先提交、成功先提交、重复取消和复核读失败，分别核对状态、通知次数、令牌和互斥 |
| 已完成 M27.2 · P1 | [ChannelDetailPage.tsx](../../web/src/pages/ChannelDetailPage.tsx) 暂停确认跟随新渠道，[TasksPage.tsx](../../web/src/pages/TasksPage.tsx) 旧选中行遮住新范围 | 按渠道编号和任务查询范围隔离确认，同一范围刷新保留交互，链接定位继续可用 | 后退与前进不复活旧确认，切换期间零写入。重新确认只提交当前编号。对照十条路由体积 |
| 已完成 M27.3 · P1 | [issue-tracker.md](issue-tracker.md) #100，取消和渠道启停冲突后仍有旧操作入口 | [queries.ts](../../web/src/features/tasks/queries.ts) 与 [queries.ts](../../web/src/features/channels/queries.ts) 等待重读。确认范围见 [web.md](../10-architecture/web.md)「数据请求与缓存」 | 双窗口对照任务终结和渠道退役。延迟重读、换代及重读失败都不能复用旧确认，每次确认只写一次 |
| 已完成 M27.4 · P1 | [issue-tracker.md](issue-tracker.md) #102，回滚失败掩盖原始拒写或绕过存储异常处理 | [TransactionRecovery.cs](../../src/TransactionRecovery.cs) 统一保留两次异常，分类仍在各仓储内，见 [system-overview.md](../10-architecture/system-overview.md)「事务故障」 | 对照回滚成功、回滚失联、保存点丢失、提交失联及取消。核对首因、连接信号、失败页、隔离与内容计数，异常文本不带载荷 |
| 已完成 M27.5 · P2 | [PostgresTaskRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresTaskRepository.cs) 直接读取调度选项，容量、互斥和监控各自维护 SQL 状态集合 | 组合根传入校验后的容量，共用 [TaskStatusSql.cs](../../src/k-spider-admin/Repository/Postgres/TaskStatusSql.cs) 区分用途。锁顺序及配置见 [admin.md](../10-architecture/admin.md)「加工积压和节点上限」 | [TaskStatusLiveTests.cs](../../tests/k-spider-admin-tests/Live/TaskStatusLiveTests.cs) 逐状态核对互斥、占槽、重试、失败与清理。另测非法配置、满载换点、同节点换代和并发建单 |
| 已完成 M27.6 · P2 | [PostgresOperationsRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresOperationsRepository.cs) 的 ReadMetricsAsync 原有 145 行，混合巡检聚合、参数和映射 | [OperationsMetricsSql.cs](../../src/k-spider-admin/Repository/Postgres/OperationsMetricsSql.cs) 按来源组织聚合，快照边界见 [admin.md](../10-architecture/admin.md)「运行诊断」 | [OperationsSnapshotLiveTests.cs](../../tests/k-spider-admin-tests/Live/OperationsSnapshotLiveTests.cs) 核对跨连接提交、损坏报告和固定查询次数。历史数据与计划对照见 [measurements.md](../30-guides/measurements.md)「巡检聚合与快照边界」 |
| 已完成 M27.7 · P2 | [RoundEngine.cs](../../src/k-spider-crawler/Engine/RoundEngine.cs) 的回填循环原本混合领取、计罚和异常优先级 | 端点和解析器按编码绑定，单条处理与轮次累计分开，见 [crawler.md](../10-architecture/crawler.md)「持续采集和回填」 | [BackfillLiveTests.cs](../../tests/k-spider-crawler-tests/BackfillLiveTests.cs) 对照推迟边界、请求与队列次序、同版隔离、跨域失败、取消和换代。[BackfillProgressTests.cs](../../tests/k-spider-crawler-tests/BackfillProgressTests.cs) 核对交错预算与异常优先级 |
| 已完成 M27.8 · P2 | [issue-tracker.md](issue-tracker.md) #103，周期增量故障遮蔽同轮重放故障 | [ArticleCycle.cs](../../src/k-spider-process/ArticleCycle.cs) 分开执行与汇报，保留 [ArticleReplay.cs](../../src/k-spider-process/ArticleReplay.cs) 的游标事务 | [ArticleCycleTests.cs](../../tests/k-spider-process-tests/ArticleCycleTests.cs) 核对顺序、次数、取消和异常归属。[CycleLiveTests.cs](../../tests/k-spider-process-tests/CycleLiveTests.cs) 对照游标、退避、隔离、心跳及其提交失败 |
| 已完成 M27.9 · P2 | [NodesPage.tsx](../../web/src/pages/NodesPage.tsx) 与 [ChannelDiagnostics.tsx](../../web/src/features/operations/ChannelDiagnostics.tsx) 主函数原各 246 行，混合快照拼装、定位和表格展示 | [connections.ts](../../web/src/features/nodes/connections.ts) 按连接关联能力，[diagnosticColumns.tsx](../../web/src/features/operations/diagnosticColumns.tsx) 与 [useDiagnosticNavigation.ts](../../web/src/features/operations/useDiagnosticNavigation.ts) 分管展示与导航 | [connections.test.ts](../../web/src/features/nodes/connections.test.ts)、[ChannelDiagnostics.test.tsx](../../web/src/features/operations/ChannelDiagnostics.test.tsx) 和 [diagnostics.spec.ts](../../web/tests/diagnostics.spec.ts) 覆盖镜像离线但连接在线、缺能力、筛选回退、缺报告和窄屏。依赖与构建对照见 [web.md](../10-architecture/web.md)「全包体积优化」 |
| 已完成 M27.10 · P3 | 原浏览器综合用例混合总览、渠道、任务和节点。管理端 Live 中预置夹具与自建表的责任不同 | 浏览器用例按场景拆分，只有静态响应跨文件共享。管理端明确核对测试库与夹具，入口和清理见 [testing.md](../30-guides/testing.md)「测试隔离」「admin PostgreSQL Live」 | 对照拆分前后的名称、数据行和断言。五组浏览器用例与三类管理端 Live 分别单跑并整组验证。[RepositoryFixtureLiveTests.cs](../../tests/k-spider-admin-tests/Live/RepositoryFixtureLiveTests.cs) 核对同名渠道与跨页夹具 |

### M27 回归与回退

首批在基线上先复现。重派先提交时 [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 捕获到旧节点编号，成功先提交的对照组通过。[channel-detail.spec.ts](../../web/tests/channel-detail.spec.ts) 和 [task-retry.spec.ts](../../web/tests/task-retry.spec.ts) 回退后各多出一个旧确认。修复后两种数据库竞争在隔离 PostgreSQL 上各通过三轮，两种历史导航在 Chromium 上各通过三轮。[AdminTaskServiceTests.cs](../../tests/k-spider-admin-tests/AdminTaskServiceTests.cs) 另行覆盖取消提交后复核读失败。

第二批以 `6dc8d7e` 为基线。[write-conflicts.spec.ts](../../web/tests/write-conflicts.spec.ts) 先复现七个失败场景，再增加换代与任务重读失败，九例在 Chromium 各通过三轮。数据库故障分阶段注入，见 [issue-tracker.md](issue-tracker.md) #102。独立批次之间的错误汇报见 M27.8。

每批先固定输入和可观察结果，再执行 [testing.md](../30-guides/testing.md)「当前门禁与目标门禁」及对应专项。发现行为偏差时只撤回该批实现，保留复现用例。公共接口、调度语义、表结构及依赖调整先走 [change-protocol.md](../50-ai/change-protocol.md)。工具链审计 [issue-tracker.md](issue-tracker.md) #101 可独立处理，避免与业务调整混改锁文件。问题 #26、#73、#76 仍按各自原有验收边界跟踪，M27 不代替发版和上线验收。

## M26 · 故障处理与模块职责

### 复查结论

2026-12-30 以 `b87d702` 加本地 M25.1–9 完成后的工作区为起点。保留管理、采集和加工三个部署单元。M25 已将建单准入、重派判定和写入阶段分开，但一次操作从输入到落库仍跨越多个模块。优先保护两件事，写失败后调用方能否判断结果，以及用户确认的对象是否就是实际请求的对象。

按本文「评审基线」的口径，起点有 154 个后端生产文件（14,053 行，其中管理端 9,631 行）、83 个前端生产文件（8,823 行）、102 个 v2 C# 测试文件和 42 个前端单测及浏览器测试文件。另检查 DDL、构建配置、脚本与发布流程的衔接。归档只核对隔离和过渡门禁。

- **可读性**。M26.1–2 完成后，用 SDK 的 Roslyn 按方法声明起止行筛查，包含特性与方法体内注释，不含构造器和局部函数声明的独立计数。管理端 386 个方法中有 10 个至少 60 行，采集端 128 个中有 7 个，加工和 gRPC 契约项目中没有。长度只用来定位。[OperationsEndpoints.cs](../../src/k-spider-admin/Api/Endpoints/OperationsEndpoints.cs) 的 77 行主要登记独立路由，可以逐个阅读。[SchedulerGrpcService.cs](../../src/k-spider-admin/Grpc/SchedulerGrpcService.cs) 在 M26.4 前的 144 行 `Connect` 则要跨越注册、替换、读循环和退出才能判断哪条连接有权写离线。
- **后端依赖方向**。M26.1–2 后按一级命名空间统计 `using`，管理端仓储和调度、仓储和任务模块互相引用。采集端内核与仓储、适配器与解析器、渠道与解析器也存在双向引用。这些是项目内部关系。[PostgresTaskRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresTaskRepository.cs) 的 `CheckRoundAsync` 和 [PostgresOperationsRows.cs](../../src/k-spider-admin/Repository/Postgres/PostgresOperationsRows.cs) 都需要到期判断。M26.5 抽出共享规则并保留锁后复读。M26.6 消除了采集内核对具体仓储的引用。任务状态集合仍从原枚举派生。
- **跨服务耦合**。[SolutionLayoutTests.cs](../../tests/k-spider-guards/SolutionLayoutTests.cs) 检查项目引用。另查到 M25 所列四个链接源码各有两个编译方。加工端的主要风险在 [ArticleQueue.cs](../../src/k-spider-process/ArticleQueue.cs) 的候选选择、[ArticleRepository.cs](../../src/k-spider-process/ArticleRepository.cs) 的行级隔离与管理端展示是否使用相同的输入版本。来源扩展还要核对 [AdapterRules.cs](../../src/k-spider-grpc/AdapterRules.cs) 和 [AdapterRegistry.cs](../../src/k-spider-crawler/Adapter/AdapterRegistry.cs) 的声明及运行时能力。优先补双端行为对照，保留各服务独立实体。
- **前端依赖方向**。用 TypeScript 语法树统计相对路径的导入、再导出及字面量动态导入，含类型引用。M26.1–2 完成后 83 个文件间有 377 条去重有向边，未发现环。三条跨功能引用中，文章抽屉和质量面板复用 [Reader.tsx](../../web/src/features/raw-data/Reader.tsx) 有明确用途。[TaskHostReview.tsx](../../web/src/features/tasks/TaskHostReview.tsx) 从 [crawl.ts](../../web/src/features/channels/crawl.ts) 读取 `statsPreset` 则让旧任务的主机判定依赖新建渠道的预设。修改预设前需锁定历史快照样例。
- **证据范围**。M26.1–4、M26.7–9 均有失败样例。M26.5–6 通过并发与故障注入对照既有行为。其余为代码审查发现的风险和维护成本，未推断线上事故、吞吐改进或覆盖率。默认门禁以外的发布、实站、检索与漏稿验证仍按本文「近期优先级」及各专项安排。

### 分批优化

每批先固定输入、失败分支与可观察结果，再改一个职责边界。P1 按影响写入结果和操作对象排序。P2 先处理并发资源的归属，再处理查询、来源与页面。P3 随相关模块变更推进。若涉及接口表示、调度、存储或认证变化，先走 [change-protocol.md](../50-ai/change-protocol.md)「契约变更的强制顺序」。

| 进度与优先级 | 位置与问题 | 本批范围 | 验收条件 |
| --- | --- | --- | --- |
| 已完成 M26.1 · P1 | [issue-tracker.md](issue-tracker.md) #85，提交失败掩盖数据库拒写 | 管理端统一事务执行，采集端分开处理批内失败和提交异常。保留配置冲突、满载和许可等待各自的结果 | 隔离库延迟约束拒写后，核对 SQLSTATE、任务与进度、配置行和许可，解除故障后重试。提交结果不明不得推断已回滚 |
| 已完成 M26.2 · P1 | [issue-tracker.md](issue-tracker.md) #86–88，编号和页码转换改变输入 | 按 [web.md](../10-architecture/web.md)「数据请求与缓存」区分文本查询和数字写入 | 浏览器核对网络参数、重放确认、错误输入零写入、筛选重置及正常翻页 |
| 已完成 M26.3 · P1 | [issue-tracker.md](issue-tracker.md) #89、#90，异常查询结果可能改变写入对象 | 写操作和详情的主键校验见 [web.md](../10-architecture/web.md)「数据请求与缓存」 | 相邻大整数和错配详情不触发误写，安全整数上界可操作，UUID 和正文数字保持原样 |
| 已完成 M26.4 · P2 | [issue-tracker.md](issue-tracker.md) #91，登记失败与旧流退出需要区分当前连接 | 拆分首帧验证、发布、读循环和统一清理，见 [admin.md](../10-architecture/admin.md)「gRPC 节点通道」 | 非法首帧不改变归属，确认失败保留原连接，旧流退出不能下线新连接，正常关闭和宿主停机后无在线残留 |
| 已完成 M26.5 · P2 | [TaskRetryService.cs](../../src/k-spider-admin/Scheduler/TaskRetryService.cs) 的重试流程与跨层到期判断 | 分开资格检查、换代未命中决定和发送。调度与巡检共享纯规则，见 [admin.md](../10-architecture/admin.md)「调度」 | 争抢同一任务只有一方换代，失败方不释放胜方占用。锁后复核、取消边界与宽限期对照通过 |
| 已完成 M26.6 · P2 | [HttpGateway.cs](../../src/k-spider-crawler/Kernel/HttpGateway.cs) 曾允许单独省略派发身份，许可归还分散在请求异常处理中 | [HostGate.cs](../../src/k-spider-crawler/Kernel/HostGate.cs) 管理许可，生产入口要求派发身份。独立保留本机解析测试入口 | 等待中取消或换代零发送，限流先发布再放行，归还失败只补记许可，异域请求仍可执行 |
| 已完成 M26.7 · P2 | [issue-tracker.md](issue-tracker.md) #92，分页计数和取页使用不同快照 | 通用分页与作业历史改用单语句，文章保留原查询。将日期、关键词和分页校验独立到 [ArticleQueryRules.cs](../../src/k-spider-admin/Api/Queries/ArticleQueryRules.cs) | 插入、删除时总数与当页一致，末页、越界、深页与排序对照通过。保持东八区日界和字面匹配 |
| 已完成 M26.8 · P2 | [issue-tracker.md](issue-tracker.md) #93，节点编码齐全仍可能用错角色。新来源需跨服务核对 | 在现有守卫中登记共享源码的编译方，修复保留编码反填，按同花顺两个同域预设核对采集、加工与诊断 | 未登记的声明式组合和错误角色在派发前被拒绝。相同原稿只改解析输入后，增量与重放结果一致，管理端不显示过时隔离项 |
| 已完成 M26.9 · P2 | [issue-tracker.md](issue-tracker.md) #94、#95，翻页旧行可写，任务核对依赖编辑预设 | [ChannelsPage.tsx](../../web/src/pages/ChannelsPage.tsx) 保留地址、筛选与编辑上下文。分离分类面板、行操作和暂停确认，固定历史任务主机样例 | 切页、切分类及回退不会沿用旧操作，冲突保留输入，取消后键盘焦点可恢复。十条路由和全包对照见 [web.md](../10-architecture/web.md)「全包体积优化」 |
| 已完成 M26.10 · P3 | 运行保障浏览器用例和采集容量测试各自集中在一个大文件，场景与夹具难以单独检查 | 按 [testing.md](../30-guides/testing.md)「测试隔离」「crawler PostgreSQL Live」分离浏览器用例、样本准备、投递采样和结果核对，保留原测试入口和资源生命周期 | 原用例与数据行齐全，单跑和整组均通过。普通 Live 与显式容量测量各自隔离 |

### 各批复测与回退

2026-12-30 · M26.1 在修改前复现管理端 3 项、采集端 3 项失败。调整后对照 8 个生产文件中的 32 个多行字符串，忽略逐行首尾空白后内容一致。使用私有套接字临时 PostgreSQL 运行 Live，管理端 77 项、采集端 125 项、加工端 25 项通过。M26.2 的文章、重放与适配器目录两组浏览器用例共 5 项通过。

2026-12-30 · M26.3 的 3 项 Chromium 操作目标专项及 6 项真实管理端浏览器用例通过。包体复测见 [web.md](../10-architecture/web.md)「全包体积优化」。M26.4 将 [SchedulerGrpcService.cs](../../src/k-spider-admin/Grpc/SchedulerGrpcService.cs) 的 `Connect` 从 144 行收拢到 47 行。管理端 Live 80 项通过，节点恢复 4 项另连续执行 3 轮，均通过。

2026-12-30 · M26.5 复测入口见 [0009-task-retry.md](../40-specs/0009-task-retry.md)「验收结论」，管理端 Live 84 项通过。M26.6 的请求故障对照见 [0020-crawl-continuity.md](../40-specs/0020-crawl-continuity.md)「验收结论」。另用隔离 PostgreSQL 连续执行 3 轮，每轮 4 项重试竞争、6 项归属与许可测试均通过。

2026-12-30 · M26.7 改动前复现 4 项失败，文章查询两项对照通过。改动后管理端 Live 93 项通过。对照数据见 [measurements.md](../30-guides/measurements.md)「管理分页的快照与执行计划」。

2026-12-30 · M26.8 修复前有 3 项快照校验和 1 项定时建单失败。修复后用 MSBuild 核对四个共享文件在 Release 下各有两个编译方。采集端 Live 129 项、加工端 Live 25 项通过。来源复测见 [0033-inline-flashes.md](../40-specs/0033-inline-flashes.md)「验收结论」。

2026-12-30 · M26.9 在 `a270d30` 的生产构建上复现两项浏览器失败，模拟新预设复现两项主机判断失败。调整后主机专项 11 项通过，渠道浏览器专项 3 项连续三轮通过。

2026-12-30 · M26.10 与 `a270d30` 对照，18 个运行保障浏览器用例的函数体逐字一致，四组单独运行及合并运行均通过。采集端 Live 发现的 129 项含数据行一致，容量用例的 45 处断言、14 段多行 SQL 与 5 个测试入口逐字一致。五个容量场景分别单跑通过。隔离实例用 `101 5 100 4 0 corpus base 1 3` 在拆分前后各完成一次对账，六个来源的原文长度、新增量与到期数一致。另跑 600 篇检索对照通过。

后续每批独立执行 [testing.md](../30-guides/testing.md)「当前门禁与目标门禁」和表中专项。若事务归属、请求对象或接口语义出现差异，保留失败用例，撤回本批实现并复查调用方。仅结构调整不得附带表迁移或放宽门禁。

## M25 · 可读性与模块边界

### 评审基线

2026-12-28 以 `b87d702` 加两轮本地重构后的工作区为起点。按物理行计，包含注释和空行。统计 `src/` 时排除归档、过渡测试、`bin/` 和 `obj/`，链接编译的源码按路径只算一次。统计 `web/src/` 时排除 `test/` 和 `*.test.*`。文件长度用于定位需要阅读的代码，验收看修改一条规则需要改动几处、能否单独测试以及结果是否保持一致。

| 范围 | 评审起点 | 判断与取舍 |
| --- | --- | --- |
| v2 后端 | 145 个 C# 文件，13,825 行，其中 admin 9,498 行 | 保留 [system-overview.md](../10-architecture/system-overview.md)「模块」的进程边界。先处理管理端的建单与派发流程、跨职责查询，单纯增加服务会引入额外的失败边界。 |
| 前端 | 79 个 TS/TSX 文件，8,802 行 | [client.ts](../../web/src/api/client.ts) 集中了 HTTP 请求，可靠性改进优先放在这里。页面保留导航和跨区域协调，字段间的联动交给功能模块。 |
| 自动化 | `tests/` 中 86 个 C# 文件，13,853 行 | [SolutionLayoutTests.cs](../../tests/k-spider-guards/SolutionLayoutTests.cs) 检查项目引用。还需核对链接源码、浏览器依赖方向和跨模块的实际行为。测试规模本身不能证明覆盖率。 |

### 从修改成本看模块边界

- **调度和对账**。同一渠道能否继续运行，涉及时间、节点和已提交任务三类状态。[RedispatchPolicy.cs](../../src/k-spider-admin/Reconciliation/RedispatchPolicy.cs) 把判断结果交给调用方执行，便于单独验证原因。[RoundAdmission.cs](../../src/k-spider-admin/Scheduler/RoundAdmission.cs) 对建单采用相同的分工。需要数据库锁才能确定的容量和代次仍留在 [TaskAssignmentLocks.cs](../../src/k-spider-admin/Repository/Postgres/TaskAssignmentLocks.cs)，避免把内存判断误当成并发保证。
- **查询和存储**。[ArticleService.cs](../../src/k-spider-admin/Api/Queries/ArticleService.cs) 直接接收具体仓储，日期、关键词和分页校验与取数在同一方法中。检索实验涉及筛选时，优先把输入校验做成可独测的函数。只有多个调用方确实需要不同实现时再考虑增加接口。SQL 的一致性仍需数据库用例证明。
- **采集和加工**。三个服务没有相互引用项目，但通过 `Compile Include` 分别链接 [ArticleInputs.cs](../../src/ArticleInputs.cs)、[DetailInputs.cs](../../src/DetailInputs.cs)、[InlineFlash.cs](../../src/InlineFlash.cs) 和 [JsonArticle.cs](../../src/JsonArticle.cs) 中的部分文件。调整其中一处要验证所有引用方。来源扩展先固定样例，保留当前部署单元和实体边界。
- **页面和业务组件**。[TaskDrawer.tsx](../../web/src/features/tasks/TaskDrawer.tsx) 已把单条任务操作和列表分开，[OperationsPage.tsx](../../web/src/pages/OperationsPage.tsx) 保留跨面板协调。跨页列表参数集中在 [listParams.ts](../../web/src/lib/listParams.ts)，渠道表单联动见 [web.md](../10-architecture/web.md)。只有展示差异的列定义保留在页面中。
- **测试与交付**。默认回归适合证明决策分支和页面交互。涉及事务、并发或锁等待的批次要在隔离 PostgreSQL 中复测，记录开始状态、操作和最终行。M25 不代替上文的发版门禁、检索实测、快讯漏稿评估或生产恢复演练。

### 执行顺序

每行按独立变更验收。M25.1–2 先保护写入结果，再收敛前端共用逻辑。M25.3–4 依次处理调度和巡检。M25.5–6 先固定来源行为再拆分写入。M25.7–8 分别处理加工和渠道配置，M25.9 随相应测试移动。后端先固定行为样例，再移动实现。涉及契约时按 [change-protocol.md](../50-ai/change-protocol.md)「契约变更的强制顺序」处理。下列验收是 [testing.md](../30-guides/testing.md)「当前门禁与目标门禁」之外各批次要重点核对的内容。

| 进度与优先级 | 位置与风险 | 单批改动 | 验收证据 |
| --- | --- | --- | --- |
| 已完成 M25.1 · P1 | [ReplayPanel.tsx](../../web/src/features/operations/ReplayPanel.tsx) 会用返回编号清除本地待核对记录，成功状态码不足以证明收到可用编号 | 在 API 层区分有编号回执、无内容写入和 JSON 查询 | 异常回执保留原请求号，人工重试后定位同一作业。新增、立即采集和空响应写入分别覆盖成功与异常。 |
| 已完成 M25.2 · P1 | [ChannelsPage.tsx](../../web/src/pages/ChannelsPage.tsx) 与 [TasksPage.tsx](../../web/src/pages/TasksPage.tsx) 各自维护筛选切页逻辑，全包接近预算 | 共用地址栏更新逻辑，减少重复请求封装。复用现有 lint 检查页面请求和基础组件依赖 | 筛选重置页码、切页保留条件、返回可恢复。对照完整生产构建和各路由首次加载，预算不变。 |
| 已完成 M25.3 · P1 | [SchedulerLoop.cs](../../src/k-spider-admin/Scheduler/SchedulerLoop.cs) 的 `DispatchRoundAsync` 原先同时处理准入、选点、建单结果不明和下发 | 手动与定时入口共享只读准入判定。恢复、建单与下发边界见 [admin.md](../10-architecture/admin.md)「调度」 | 同一渠道并发只建一单，满载不占名额，建单回执丢失后按原进度恢复。用 [WorkloadLiveTests.cs](../../tests/k-spider-admin-tests/Live/WorkloadLiveTests.cs) 和 [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 验证。 |
| 已完成 M25.4 · P1 | [PostgresOperationsRepository.cs](../../src/k-spider-admin/Repository/Postgres/PostgresOperationsRepository.cs) 原先同时承载结构自检、巡检、质量统计、样本和恢复操作 | 分离启动自检、实时查询、历史样本与恢复操作，保留整批聚合。职责见 [admin.md](../10-architecture/admin.md)「文章与运行保障」「运行诊断」 | 缺列仍在启动时失败，空渠道保留全局汇总，旧恢复编号不能解除新故障。对照 [MonitorLiveTests.cs](../../tests/k-spider-admin-tests/Live/MonitorLiveTests.cs) 与 [ArticleQualityLiveTests.cs](../../tests/k-spider-admin-tests/Live/ArticleQualityLiveTests.cs)。 |
| 已完成 M25.5 · P2 | 快照校验、采集键与加工匹配曾各自判断来源，调整编码时容易失配 | 按 [crawler.md](../10-architecture/crawler.md)「适配器契约」拆分配对与来源键职责，解析器登记见 [process.md](../10-architecture/process.md)「结构与约定」 | [SourceBindingTests.cs](../../tests/k-spider-crawler-tests/SourceBindingTests.cs) 验证预设与错配，[ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs) 核对版本。真实夹具的来源键、同主机归属和 gRPC v1 字段保持一致。覆盖情况与 [issue-tracker.md](issue-tracker.md) #76 分开评估。 |
| 已完成 M25.6 · P2 | 原 `RawWrites.cs` 混合列表提交、详情领取和单行拒写隔离，难以定位失败边界 | 按 [crawler.md](../10-architecture/crawler.md)「数据访问」拆分职责，保留 [RoundRepository.cs](../../src/k-spider-crawler/Repository/RoundRepository.cs) 的事务与代次检查 | [ListWritesLiveTests.cs](../../tests/k-spider-crawler-tests/ListWritesLiveTests.cs) 核对三种模式下的页进度回滚，[DetailWritesLiveTests.cs](../../tests/k-spider-crawler-tests/DetailWritesLiveTests.cs) 验证拒写隔离和健康行继续写入。取消与换代见 [DispatchLiveTests.cs](../../tests/k-spider-crawler-tests/DispatchLiveTests.cs)，冷却见 [HostCooldownLiveTests.cs](../../tests/k-spider-crawler-tests/HostCooldownLiveTests.cs)。 |
| 已完成 M25.7 · P2 | [ArticleRepository.cs](../../src/k-spider-process/ArticleRepository.cs) 同时协调增量隔离与重放退避，失败时容易混淆批内回退和事务提交 | 按 [process.md](../10-architecture/process.md)「周期与重放作业」分离重放进度与退避，保留统一提交入口和共用队列 | [ReplayLiveTests.cs](../../tests/k-spider-process-tests/ReplayLiveTests.cs) 覆盖跨批恢复、进度与退避拒写、延迟提交失败。[RecoveryLiveTests.cs](../../tests/k-spider-process-tests/RecoveryLiveTests.cs) 和 [QueueLiveTests.cs](../../tests/k-spider-process-tests/QueueLiveTests.cs) 复测锁等待、隔离与心跳。 |
| 已完成 M25.8 · P2 | 渠道表单同时维护预设、适配器、模式、追新预算与调度开关 | 按 [web.md](../10-architecture/web.md) 分离目录配对、方案切换与调度字段，保留表单统一提交 | [ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 覆盖连续套用预设、试采关闭调度、历史编码和冲突重试，核对未知扩展、大整数和微秒版本。[configuration-reading.spec.ts](../../web/tests/configuration-reading.spec.ts) 验证默认配对与实际提交一致。 |
| 已完成 M25.9 · P3 | 采集轮次与控制台的场景曾和环境初始化交错，定位失败耗时 | [RoundLiveTests.cs](../../tests/k-spider-crawler-tests/RoundLiveTests.cs) 和 [ConsoleLiveTests.cs](../../tests/k-spider-admin-tests/Live/ConsoleLiveTests.cs) 保留隔离库生命周期，按业务拆分同一测试类。场景入口见 [testing.md](../30-guides/testing.md)「crawler PostgreSQL Live」「admin PostgreSQL Live」 | 对照测试发现清单和 TRX 的完整名称、数据行、分类与结果，核对断言和夹具调用。原有方法名仍可直接筛选。 |

### 已验收批次

- 2026-12-29 · M25.1 和 M25.2 的缺陷复现及回归入口见 [issue-tracker.md](issue-tracker.md) #81、#82。列表参数用例见 [listParams.test.ts](../../web/src/lib/listParams.test.ts)，分层检查和同源构建对照见 [web.md](../10-architecture/web.md)「依赖规则」「全包体积优化」。
- 2026-12-29 · M25.3 在 [SchedulerLoopTests.cs](../../tests/k-spider-admin-tests/SchedulerLoopTests.cs) 固定两个入口交错建单、候选耗尽、任务清理后复核进度等场景。M25.4 新增空渠道汇总和隔离编号换代回归。两批合并后在私有套接字临时库运行管理端 Live，74 项通过。[ScheduledLiveTests.cs](../../tests/k-spider-crawler-tests/ScheduledLiveTests.cs) 的两项跨进程重启场景均通过。另用缺少 `sys_article_job.pending_count` 的独立 schema 启动 Release 管理端，进程在监听前报告列名并以 1 退出。
- 2026-12-29 · M25.5 对照重构前后的 12,360 组快照，校验结果、错误信息和序列化输出一致。[ContinuityLiveTests.cs](../../tests/k-spider-process-tests/ContinuityLiveTests.cs) 在地址与更新时间不变时双向切换同花顺要闻与快讯，核对增量加工归属。M25.6 拆分前后 19 段多行 SQL 逐段一致。两批合并后使用私有套接字临时库，采集 Live 120 项与补充的 3 项拒写用例、加工 Live 20 项、管理端 Live 74 项全部通过。
- 2026-12-29 · M25.7 拆分前后 6 段多行 SQL 逐段一致，私有套接字临时库加工 Live 25 项通过。M25.8 的 [channelAdapters.test.ts](../../web/src/features/channels/channelAdapters.test.ts) 配对用例 4 项、渠道表单 22 项和配置与阅读 Chromium 用例 8 项通过。两项修复的复现与证据见 [issue-tracker.md](issue-tracker.md) #83、#84。
- 2026-12-30 · M25.9 拆分前后，采集与管理端共 419 项测试的 Live、非 Live 发现清单分别一致。使用 SDK 的 Roslyn 逐成员对照两个测试类，类级属性和 204 个成员的声明及实现保持一致。按原完整方法名在隔离 PostgreSQL 中复跑本次移动的 42 个方法，采集 32 项、管理端 25 项均通过，逐例结果与拆分前一致。

### 复查与回退

每批只改变一个可独立验证的行为或职责。先保留失败样例或重构前的对照结果，再核对同一输入的输出、事务结果及请求次数。出现失配时保留回归用例，撤回对应实现并记录差异。性能结论另按 [measurements.md](../30-guides/measurements.md) 的相应负载复测，不能从文件变短或测试提速推断生产吞吐。

## 已完成阶段索引

功能交付按 [40-specs/README.md](../40-specs/README.md) 查验收结论，缺陷修复按 [issue-tracker.md](issue-tracker.md) 查编号。以下保留历史决策引用的阶段和远端证据。

### M1 · 文档治理

文档归属与检查见 [docs/README.md](../README.md)。

### M1.5 · 工程基座加固

门禁范围见 [testing.md](../30-guides/testing.md)「当前门禁与目标门禁」。

### M2 · 分布式与调度

调度与节点协议见 [distributed.md](../10-architecture/distributed.md)。

### M8 · 生产可靠性与采集完整性

- [x] M8.1 统一依赖与联网门禁。提交 `5af8c20` 的 [日常 CI](https://github.com/kyssion/k-spider-dotnet/actions/runs/51522453511) 和 [Linux x64 隔离演练](https://github.com/kyssion/k-spider-dotnet/actions/runs/51522453581) 均通过，范围见 [testing.md](../30-guides/testing.md)「发布演练」。

## 暂不考虑

项目级非目标（v1 兼容、采集侧深解析、预建分析层、平台特定 AI 配置）以
[vision.md](vision.md)「非目标」为准，本文不重复；这里只保留尚未进入 vision 的评估结论。

| 事项 | 不做的原因 |
| --- | --- |
| DDL 自动向下迁移 | 三份 DDL 是幂等基线；涉及数据删除的变更先确认备份与恢复方案 |
