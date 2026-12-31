# 问题追踪

> 状态：持续更新
> 最后更新：2026-12-31

仅登记可定位的问题。能力规划见 [roadmap.md](roadmap.md)。修复后保留编号、结论和回归证据。

## 开放中

| # | 问题 | 影响 | 复现/证据 | 处理方向 |
| --- | --- | --- | --- | --- |
| 101 | 前端开发依赖审计有 3 条中等级别提示，涉及 2 个公告 | ESLint 工具链使用 [pnpm-lock.yaml](../../web/pnpm-lock.yaml) 中的 minimatch 11.0.22 及其依赖 @isaacs/nonrecursive-glob-match 1.1.10 | 2026-12-31 执行 `pnpm --dir web audit --audit-level moderate --registry https://registry.npmjs.org/ --json`，返回 GHSA-p9q2-3w37-w9wr 和 GHSA-69rp-mmxg-f33g，后者同时列出两个包。高危和严重均为 0 | 单独核对 [pnpm-workspace.yaml](../../web/pnpm-workspace.yaml) 的覆盖范围与锁文件。按审计修复范围分别验证 11.0.25、1.1.11 或更高兼容版本，复测冻结安装、检查规则和中等级别审计 |
| 26 | 证监会要闻实站试采尚未通过 | 现站详情入库和加工缺少实证 | [testing.md](../30-guides/testing.md)「四站小批量实测」 | 核实官方公开直达入口与访问条件，取得授权后再小批量复测，保留跳转限制 |
| 73 | 大库全文检索并发超时 | 偏载时共享名额可能拖慢轻载客户端。隔离测试按日期预留能缩短单日等待，仍有宽日期超期 | [measurements.md](../30-guides/measurements.md)「多客户端检索与日期预留」「检索排队和请求期限」及「隔离库文章检索索引对照」 | 对照固定预留和临时借用，核对后到请求的等待与取消，保留字面匹配和精确总数 |
| 76 | 两页快讯任务完成仍可能漏稿 | 格隆汇突发超过窗口时缩短间隔仍会漏稿，额外页数受起点和批量影响。同花顺重派时页码移动也可能跳过旧稿 | [measurements.md](../30-guides/measurements.md)「格隆汇补读预算」「快讯轮询间隔与重派成本」及「快讯缺口的可辨识性」 | 核对预算不足及续读异常时的停止条件和时效，避免把未知缺口报成精确漏稿数 |

## 已处理

| # | 问题 | 结论 |
| --- | --- | --- |
| 114 | 详情失败后状态回写拒绝，首次异常丢失 | [DetailReportingLiveTests.cs](../../tests/k-spider-crawler-tests/DetailReportingLiveTests.cs) 在原实现复现 HTTP、解析、主机冷却和缺域名四条路径丢失首因，节点日志只剩存储错误。修复后能同时核对首因及登记 SQLSTATE，日志不含响应、地址参数和驱动正文，详情重试位置和计数未变。 |
| 113 | 重派等待容量锁时节点能力改变，仍按旧连接判断异域回填 | [RetryCooldownLiveTests.cs](../../tests/k-spider-admin-tests/Live/RetryCooldownLiveTests.cs) 在 `9b499ee` 复现三种误放行和一种漏放行。锁后读取能力后，丢失域名、版本不符、离线和满载均保留原行与渠道互斥，新增能力可换代一次。无冷却的对照正常重试。 |
| 112 | 超出安全整数的重放区间被舍入后仍可确认 | 隔离库中起止均为 `9007199254740993`，旧窗口提示从 `9007199254740992` 继续且提交返回 204。修复后通过真实管理端重测，该行提示无法核对，无恢复按钮、无新增 POST。库内仍为 paused，起止原值、游标 0。混合列表回归见 [recovery-conflicts.spec.ts](../../web/tests/recovery-conflicts.spec.ts)。 |
| 111 | 已读到新的暂停游标，旧窗口仍按原提示提交 | 隔离库区间 5–18，打开确认后另发恢复请求，模拟游标从 8 推进到 12 再次暂停。旧实现提示从 9 继续仍返回 204。修复后轮询使旧窗口失效，发出 0 次 POST。重新打开提示从 13 继续，提交 1 次返回 204，库内 queued、游标 12。最后一次读取后的并发边界见 [roadmap.md](roadmap.md)「M29 回归与回退」。 |
| 110 | 任务重试冲突后仍是失败状态，旧的确认按钮继续生效 | [task-retry.spec.ts](../../web/tests/task-retry.spec.ts) 在旧构建的列表和详情链接两条路径均观察到一个未撤下的确认按钮。修复后重读新原因，须主动发起新确认才会发出第二次 POST，规则见 [web.md](../10-architecture/web.md)「数据请求与缓存」。 |
| 109 | 截断长取消原因时切断代理对，或原因含空字符，取消返回 500 | [TaskReasonLiveTests.cs](../../tests/k-spider-admin-tests/Live/TaskReasonLiveTests.cs) 在原实现上复现两次 500。修复后读取实际持久化原因并检查重复取消，推送失败和放弃沿用同一处理，见 [admin.md](../10-architecture/admin.md)「调度」。 |
| 108 | 列表中断时失败页也无法登记，原始原因丢失 | [PageReportingLiveTests.cs](../../tests/k-spider-crawler-tests/PageReportingLiveTests.cs) 在旧实现上仅得到补记的 PostgreSQL 异常。修复后核对 HTTP 状态、解析异常或原页的 23514 与补记的 22012，异常输出不含载荷。处理见 [crawler.md](../10-architecture/crawler.md)「持续采集和回填」。 |
| 107 | 搜索后打开文章，回退到空列表仍能核对旧稿或进入重放 | [article-navigation.spec.ts](../../web/tests/article-navigation.spec.ts) 在旧实现上仍观察到一个抽屉。修复后对照历史往返、错页重试及响应晚于关闭或重新打开的情况，核对正文、地址、原文与重放编号。 |
| 106 | 非数字或合法长整数导致分类和渠道条件消失，`hasDetail=maybe` 被当成否 | [list-scope.spec.ts](../../web/tests/list-scope.spec.ts) 在旧实现上以 `9007199254740993` 筛选分类却未发送该参数。修复后核对非法地址的请求数、缓存操作入口和长整数原文，见 [web.md](../10-architecture/web.md)「数据请求与缓存」。 |
| 105 | 单条存储拒写后登记隔离或重放退避又失败，调用方只看到后一次错误 | [DetailWritesLiveTests.cs](../../tests/k-spider-crawler-tests/DetailWritesLiveTests.cs) 和 [RecoveryFailureLiveTests.cs](../../tests/k-spider-process-tests/RecoveryFailureLiveTests.cs) 在旧实现上收到 22012，原始 23514 被遮蔽。修复后分别检查两次 SQLSTATE、脱敏输出、回滚结果和首次有效登记，见 [system-overview.md](../10-architecture/system-overview.md)「事务故障」。 |
| 104 | 重放或隔离恢复失败后仍能原地再提交，作业筛选回退后旧确认仍在 | [recovery-conflicts.spec.ts](../../web/tests/recovery-conflicts.spec.ts) 构造同一作业在另一游标再次暂停、记录消失、回执中断、两类隔离记录换号和历史往返。逐次核对恢复路径与写入次数，处理见 [web.md](../10-architecture/web.md)「数据请求与缓存」。 |
| 103 | 重放拒写后增量也报错，调用方只能看到后者 | [CycleLiveTests.cs](../../tests/k-spider-process-tests/CycleLiveTests.cs) 在修复前分别收到 P0001 与 22012，遮蔽了重放的 23514。修复后验证两条异常链和实际提交结果，汇报边界见 [process.md](../10-architecture/process.md)「周期与重放作业」。 |
| 102 | 事务失败后再遇回滚失联，管理端丢失 SQLSTATE 22012，加工端抛出 ObjectDisposedException | 管理端 [CommitLiveTests.cs](../../tests/k-spider-admin-tests/Live/CommitLiveTests.cs) 在拒写后等待写连接超时，区分提交失联与请求取消。采集端 [CommitLiveTests.cs](../../tests/k-spider-crawler-tests/CommitLiveTests.cs) 检查批次、许可及目录。加工端 [WorkloadLiveTests.cs](../../tests/k-spider-process-tests/WorkloadLiveTests.cs) 核对隔离与心跳，[ReplayLiveTests.cs](../../tests/k-spider-process-tests/ReplayLiveTests.cs) 核对保存点恢复失败。[TransactionRecoveryTests.cs](../../tests/k-spider-admin-tests/TransactionRecoveryTests.cs) 检查异常格式化。 |
| 100 | 任务取消和渠道暂停遇到 409 后没有重读，旧确认仍可点击 | [write-conflicts.spec.ts](../../web/tests/write-conflicts.spec.ts) 在两窗口间模拟任务终结或渠道退役，核对列表、详情和恢复操作。重读失败后重试只发查询，换代后须重新打开确认。 |
| 99 | 任务页打开失败行的重试确认，再回退到全部状态，抽屉仍可提交上一范围的重试 | [task-retry.spec.ts](../../web/tests/task-retry.spec.ts) 核对回退与前进均清除旧确认，写请求数为零。 |
| 98 | 同一文档内从渠道 2 回退到渠道 1，已打开的暂停窗口跟着改为渠道 1 | [channel-detail.spec.ts](../../web/tests/channel-detail.spec.ts) 构造两条相邻详情历史，核对旧弹窗关闭、重新确认前零提交及最终请求路径。隔离规则见 [web.md](../10-architecture/web.md)「数据请求与缓存」。 |
| 97 | 取消预读后重派先提交，库内已取消新代次，流上仍向旧节点发送原令牌 | [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 用表锁控制更新顺序，对照重派与节点成功两条路径。[AdminTaskServiceTests.cs](../../tests/k-spider-admin-tests/AdminTaskServiceTests.cs) 注入提交后读失败。处理见 [admin.md](../10-architecture/admin.md)「调度」。 |
| 96 | 跨重启组合演练偶发在收尾超时，最后一轮停在 `run_failed:0` | [ScheduledLiveTests.cs](../../tests/k-spider-crawler-tests/ScheduledLiveTests.cs) 消除刚建单就暂停渠道的竞态，沿用 35 秒上限，增加暂停后复核。临时副本在末轮 `pushed → running` 时持锁，执行收尾第一步后释放。两种场景修复前均超时，修复后均通过。演练顺序见 [testing.md](../30-guides/testing.md)「crawler PostgreSQL Live」。 |
| 95 | 模拟新预设更换列表入口后，省略采集规则的统计局历史任务显示了新主机 | [TaskHostReview.test.tsx](../../web/src/features/tasks/TaskHostReview.test.tsx) 替换编辑器预设，核对 v1 缺省、显式空值、自带规则和无法识别的快照。判据见 [web.md](../10-architecture/web.md)「运行排查」。 |
| 94 | 同筛选翻页占位时上页写按钮仍可用，浏览器回退后旧范围的确认框仍能提交 | [channels.spec.ts](../../web/tests/channels.spec.ts) 阻塞第二页响应并检查两种状态的六个按钮，核对切换分类后的实际恢复编号、键盘取消和回退。处理见 [web.md](../10-architecture/web.md)「数据请求与缓存」。 |
| 93 | 把统计局的列表和详情编码反填并省略规则，节点上报两个编码后，定时扫描仍创建了任务 | [AdapterRules.cs](../../src/k-spider-grpc/AdapterRules.cs) 在进入旧节点兼容路径前核对两端保留编码。[ExecutionContractTests.cs](../../tests/k-spider-grpc-tests/ExecutionContractTests.cs) 覆盖反填和单端冒用，[SchedulerLoopTests.cs](../../tests/k-spider-admin-tests/SchedulerLoopTests.cs) 核对手动、定时均不建单、不发送、不推进进度。 |
| 92 | 任务、作业历史在计数与取页之间发生提交时，响应混合两个时刻的结果 | [PostgresRepositoryBase.cs](../../src/k-spider-admin/Repository/Postgres/PostgresRepositoryBase.cs) 合并为单语句。双连接的插入、删除复现和执行计划见 [measurements.md](../30-guides/measurements.md)「管理分页的快照与执行计划」。 |
| 91 | 同一节点重连时确认帧写失败，注册表仍是原采集节点，数据库却保留了未接管的 process 类型和设备 | [SchedulerGrpcService.cs](../../src/k-spider-admin/Grpc/SchedulerGrpcService.cs) 在退出时按连接引用核对镜像归属。[NodeRecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/NodeRecoveryLiveTests.cs) 的 FailedAckDoesNotPublishOrDisplaceOwner 分别核对首次登记、替换失败、后续重试及正常关闭。 |
| 90 | 主机核对返回数值 19 时，确认解除主机等待会被当作恢复作业 19 | [queries.ts](../../web/src/features/operations/queries.ts) 按确认对象选择端点，[recovery.spec.ts](../../web/tests/recovery.spec.ts) 验证错误编号不写入，合法 UUID 仍按原主机许可恢复。 |
| 89 | 查询响应的相邻长整数主键可能合并，任务或渠道详情也可能返回其他对象，仍提供写入口 | [identifiers.test.ts](../../web/src/api/identifiers.test.ts) 用原始响应对照列表、单条和写入校验。[task-actions.spec.ts](../../web/tests/task-actions.spec.ts) 和 [channel-detail.spec.ts](../../web/tests/channel-detail.spec.ts) 检查异常时无操作入口，重新读取后仅向指定任务或渠道发请求。 |
| 88 | 适配器目录只解析页码开头，`page=2e2` 会跳过首屏 | [AdapterCatalogPage.tsx](../../web/src/pages/AdapterCatalogPage.tsx) 按完整页码解析。[adapters.spec.ts](../../web/tests/adapters.spec.ts) 用 21 条记录对照异常页码与第二页。 |
| 87 | 重放起点 `11.99999999999999999` 被当成 12，指数形式也能打开确认框 | [ReplayPanel.tsx](../../web/src/features/operations/ReplayPanel.tsx) 先检查输入原文。[article-identifiers.spec.ts](../../web/tests/article-identifiers.spec.ts) 核对错误区间无确认、无写入，纠正后仅提交一次。 |
| 86 | 文章列表把地址中的渠道 `9007199254740993` 查成了 `9007199254740992` | [ArticlesPage.tsx](../../web/src/pages/ArticlesPage.tsx) 保留筛选文本。[article-identifiers.spec.ts](../../web/tests/article-identifiers.spec.ts) 对照首次查询、追加关键词和重置后的请求参数。 |
| 85 | 管理端和采集端提交遭拒后再次回滚，原始 SQLSTATE 丢失，建单可能误判为结果未知，配置冲突未正确返回 | 管理端 [CommitLiveTests.cs](../../tests/k-spider-admin-tests/Live/CommitLiveTests.cs) 在提交时拒绝建单、放弃和重复配置。采集端 [CommitLiveTests.cs](../../tests/k-spider-crawler-tests/CommitLiveTests.cs) 核对目录和许可拒写及恢复，[ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 核对首屏进度和错误原因。 |
| 84 | 仅登记 JSON 列表与 HTML 详情时，新建渠道不手选详情，下拉框显示 HTML，正文提示和节点核对仍使用 JSON | [channelAdapters.ts](../../web/src/features/channels/channelAdapters.ts) 按兼容顺序从已登记详情中选取默认值。[configuration-reading.spec.ts](../../web/tests/configuration-reading.spec.ts) 核对预览、提交编码和冲突后的正文选择器。 |
| 83 | 延迟约束拒绝提交重放进度后，对已结束事务再次回滚，掩盖数据库异常并中断本轮增量 | [ArticleRepository.cs](../../src/k-spider-process/ArticleRepository.cs) 区分批内异常和提交失败。[ReplayLiveTests.cs](../../tests/k-spider-process-tests/ReplayLiveTests.cs) 在提交时触发异常，核对原始 SQLSTATE、增量心跳、重放游标和隔离计数。 |
| 82 | 渠道详情地址中的 `9007199254740993` 被舍入为其他编号后发起请求 | [listParams.ts](../../web/src/lib/listParams.ts) 统一解析编号，[ChannelDetailPage.tsx](../../web/src/pages/ChannelDetailPage.tsx) 对非法值禁用查询。[channel-detail.spec.ts](../../web/tests/channel-detail.spec.ts) 验证请求数为零和列表回退。 |
| 81 | 重放提交收到 `202` 和 `{}` 后清除待核对记录，跳转到 `id=undefined` | [client.ts](../../web/src/api/client.ts) 在进入成功回调前校验编号。[client.test.ts](../../web/src/api/client.test.ts) 覆盖错误状态和载荷，[replay.spec.ts](../../web/tests/replay.spec.ts) 复测刷新后用原请求编号人工核对。 |
| 80 | 切换筛选时渠道页仍可操作旧渠道 | [queries.ts](../../web/src/features/channels/queries.ts) 限定翻页占位范围，切换中的回归见 [queries.test.tsx](../../web/src/features/channels/queries.test.tsx) |
| 79 | 渠道保存冲突后目录刷新失败，表单输入丢失 | [ConfigurationDialog.tsx](../../web/src/features/channels/ConfigurationDialog.tsx) 保留字段并允许重试，冲突与恢复见 [ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) |
| 78 | 连接回调包装的 DNS 失败可能扣减详情重试次数 | [SourceFailure.cs](../../src/k-spider-crawler/Kernel/SourceFailure.cs) 统一识别解析失败，错误分类和资源状态回归见 [ReleaseTests.cs](../../tests/k-spider-crawler-tests/ReleaseTests.cs)、[RequestLiveTests.cs](../../tests/k-spider-crawler-tests/RequestLiveTests.cs) |
| 77 | 管理列表大页码可能返回首页或触发数据库错误 | 分页计算见 [admin.md](../10-architecture/admin.md)「REST 管理 API」，内存与实库共用 [PaginationTests.cs](../../tests/k-spider-admin-tests/PaginationTests.cs) 的断言，实库入口见 [OverviewLiveTests.cs](../../tests/k-spider-admin-tests/Live/OverviewLiveTests.cs) |
| 75 | 主机休眠时容量测量可能低估吞吐，原迟到检查仍通过 | [CapacityTraffic.cs](../../tests/k-spider-crawler-tests/CapacityTraffic.cs) 新增墙钟偏差检查，异常样本与重跑见 [measurements.md](../30-guides/measurements.md)「部署模板与快速轮询」 |
| 74 | 新浪财经稿件尾部推广和责任编辑进入正文，搜索推广词误命中 | [QualityTests.cs](../../tests/k-spider-process-tests/QualityTests.cs) 对照同一原稿升级前后的内容与重放。[CapacityResults.cs](../../tests/k-spider-crawler-tests/CapacityResults.cs) 核对推广语零命中和原文字节，规则见 [process.md](../10-architecture/process.md)「结构与约定」 |
| 69 | 渠道到期却没有任务时无法区分节点离线、能力和容量 | 按 [0042-schedule-wait.md](../20-adr/0042-schedule-wait.md) 补充诊断。[WorkloadLiveTests.cs](../../tests/k-spider-admin-tests/Live/WorkloadLiveTests.cs) 覆盖心跳与库内配额、原因切换、建单解除及去重，[diagnostics.spec.ts](../../web/tests/diagnostics.spec.ts) 核对告警定位 |
| 70 | 列表主机许可过期未释放时，未发送请求仍触发自动重派 | 按 [0043-unreleased-host-retry.md](../20-adr/0043-unreleased-host-retry.md) 扩展保护。[RetryCooldownLiveTests.cs](../../tests/k-spider-admin-tests/Live/RetryCooldownLiveTests.cs) 核对三种写入模式、有效占用、整轮期限、推送失败和可执行的异域历史 |
| 71 | 领取详情在队首资源行等待，期间占有任务锁 | [WorkloadLiveTests.cs](../../tests/k-spider-crawler-tests/WorkloadLiveTests.cs) 持有首行锁直到后项写入和独立连接取消成功，解锁后下一轮补齐 |
| 72 | 重放回执丢失后刷新、离开页面或换区间会遗失原请求标识 | [replay.spec.ts](../../web/tests/replay.spec.ts) 核对重试、主动重放、取消确认与存储不可用时的提示 |
| 67 | 新增巡检表后，旧守卫仍按七张系统表检查 | [DdlContractTests.cs](../../tests/k-spider-guards/DdlContractTests.cs) 用实际建表集合反查各基线清单，补入巡检表及其注释检查 |
| 68 | 日常 CI 生成过渡测试报告后未核对逐例清单 | [ci.yml](../../.github/workflows/ci.yml) 的后端作业读取本次运行的指定报告，检查规则见 [testing.md](../30-guides/testing.md)「测试分层」 |
| 66 | 列表主机冷却时空重派消耗次数 | [RetryCooldownLiveTests.cs](../../tests/k-spider-admin-tests/Live/RetryCooldownLiveTests.cs) 核对可执行待办和节点能力，跨进程恢复见 [0025-scheduled-recovery.md](../40-specs/0025-scheduled-recovery.md) |
| 64 | 旧编辑表单可能覆盖其他窗口刚执行的暂停 | [real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) 双窗口检查编辑冲突和刷新后状态 |
| 65 | 重放回执丢失后再次提交可重复入队 | [ReplayLiveTests.cs](../../tests/k-spider-admin-tests/Live/ReplayLiveTests.cs) 验证并发去重、冲突与主动重放 |
| 58 | 还原演练错误拒绝未配置计划的渠道 | 复现和阻断验证见 [testing.md](../30-guides/testing.md)「指定 Linux 测试机」 |
| 59 | 换版大量积压拖延新稿，隔离记录与历史清理锁阻塞整批 | [WorkloadLiveTests.cs](../../tests/k-spider-process-tests/WorkloadLiveTests.cs) 复核轮转、单条批量重启、让锁与补偿 |
| 60 | 告警随数量改变反复恢复，心跳无法辨别文章停滞 | [OperationsScanLiveTests.cs](../../tests/k-spider-admin-tests/Live/OperationsScanLiveTests.cs) 验证告警身份与积压年龄，展示回归见 [recovery.spec.ts](../../web/tests/recovery.spec.ts) |
| 61 | 空转重复读取、正文查询重复匹配和预算统计名称有歧义 | 测量口径与结果见 [0024-workload.md](../40-specs/0024-workload.md)「验收结论」 |
| 62 | 心跳滞后时单节点可能积累大量排队派发 | [WorkloadLiveTests.cs](../../tests/k-spider-admin-tests/Live/WorkloadLiveTests.cs) 覆盖百渠道、手动竞争、满载重派、备选节点和释放补偿 |
| 63 | 忙主机占用整轮等待时间，其他主机无法回填 | [WorkloadLiveTests.cs](../../tests/k-spider-crawler-tests/WorkloadLiveTests.cs) 覆盖未释放许可和未提交行锁，核对独立主机继续处理 |
| 1 | v1 测试去留与替代范围不清 | [legacy-tests.md](../30-guides/legacy-tests.md) 逐例记录交集和差异，独立门禁继续执行。将来退出需另行确认等价断言和旧来源范围 |
| 6 | 待确认事项分散，已决条目与未来事项混列 | 契约入口归 [20-adr/README.md](../20-adr/README.md)「待确认」，工具与流程归 [30-guides/README.md](../30-guides/README.md)「指南待确认索引」 |
| 7 | 旧服务归档边界不明确 | 按 [0037-workload-and-acceptance.md](../20-adr/0037-workload-and-acceptance.md) 保持只读，隔离断言见 [SolutionLayoutTests.cs](../../tests/k-spider-guards/SolutionLayoutTests.cs) |
| 51 | 验证页携带 1200 秒等待头，换节点 61 秒后仍发出请求 | [RequestLiveTests.cs](../../tests/k-spider-crawler-tests/RequestLiveTests.cs) 的 DeniedResponseHonorsHeader 核对秒数、日期及正常页，[QueueLiveTests.cs](../../tests/k-spider-crawler-tests/QueueLiveTests.cs) 的 RestrictionPreservesLongWait 覆盖列表和详情 |
| 52 | 许可排队期间取消或换代，旧任务仍发送一次请求 | [RequestLiveTests.cs](../../tests/k-spider-crawler-tests/RequestLiveTests.cs) 中 LostOwnerNeverSendsAfterWaiting 与 RecheckEveryPageAndDetail 检查失效、到期、分页和归还许可 |
| 53 | 历史失败计数损坏且详情返回 404 时，记录失败报 22P02 并中断回填 | [RequestLiveTests.cs](../../tests/k-spider-crawler-tests/RequestLiveTests.cs) 检查健康详情与排队位置，[RecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/RecoveryLiveTests.cs) 核对异常计数和恢复，[QueueLiveTests.cs](../../tests/k-spider-admin-tests/Live/QueueLiveTests.cs) 核对选点 |
| 54 | 仅锁到期重试文章的结果行，增量健康行与心跳连续回滚 | [RecoveryLiveTests.cs](../../tests/k-spider-process-tests/RecoveryLiveTests.cs) 的 LockedResultLeavesHealthyWork 与 UpgradeUsesBoundedBatches 核对让行、名额补偿和解锁后重试 |
| 55 | 人工恢复后立即报告已经停滞一天 | [RecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/RecoveryLiveTests.cs) 检查恢复窗口、再次停滞、重复恢复和系统基线升级 |
| 56 | 模拟还原后缺主机恢复唯一键，数据摘要相同但管理端无法启动 | [rehearse-release.sh](../../scripts/rehearse-release.sh) 覆盖缺索引拒绝和完整副本三服务重启 |
| 57 | 混合段落包含隐藏标记，显式隐藏的正文也被当作成功 | [RecoveryLiveTests.cs](../../tests/k-spider-process-tests/RecoveryLiveTests.cs) 覆盖五类来源、备用容器和版本重算 |
| 45 | JSON 列表收到八种 HTTP 200 验证页，两次派发共请求 16 次，无共享冷却 | [QueueLiveTests.cs](../../tests/k-spider-crawler-tests/QueueLiveTests.cs) 中 RestrictionPrecedesFormatAndWrite 核对第二次零访问，NativeRestrictionAndOrdinaryFormatError 区分内置入口与普通内容错误 |
| 46 | 宽选择器 body 接收滑块验证页，详情与任务均记成功 | [RuleTests.cs](../../tests/k-spider-crawler-tests/RuleTests.cs) 覆盖限制页与正常文章提及验证的对照，写入检查见第 45 项同一用例 |
| 47 | 详情 1 持锁，客户端命令超时，三轮增量心跳后详情 8 的独立重放仍排队 | [QueueLiveTests.cs](../../tests/k-spider-process-tests/QueueLiveTests.cs) 中 ReplayLockYieldsWithoutSkipping 验证第二个作业完成与原作业续做，CancelReplayPreservesProgress 覆盖等锁取消 |
| 48 | 失败资源的日期含非法月份，连续领取报 22008 | [QueueLiveTests.cs](../../tests/k-spider-crawler-tests/QueueLiveTests.cs) 中 InvalidRetryDoesNotBlockFollowingSource 验证后续行可领，校正后按原位置恢复 |
| 49 | 固定两组待办和节点，五轮均选只兼容受限历史主机的节点 | [QueueLiveTests.cs](../../tests/k-spider-admin-tests/Live/QueueLiveTests.cs) 中 ScheduleOldestExecutableHistory 覆盖许可、冷却、重排时间、内容退避和同版存储隔离 |
| 50 | 暂停和退役渠道连续重派三次耗尽额度 | [QueueLiveTests.cs](../../tests/k-spider-admin-tests/Live/QueueLiveTests.cs) 中 ReconciliationHonoursChannelStateAndDeadline、PauseWinsAgainstWaitingRedispatch 与 RetiredRoundRequiresEvidence 核对锁后状态、代次、探测证据和期限 |
| 39 | 冷却写入被拒后另一节点在第 60 秒再次请求。429 要求等待 1200 秒，拒写后只剩许可 | [ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 中 UnconfirmedRateLimitRequiresReviewAfterExpiry 核对到期后零新增请求，TransientReleaseRetriesPreserveConfirmedDeadline 核对补记次数和期限 |
| 40 | 历史冲突重派先改写代次再检查互斥。同渠道 running 与 run_failed 分别在互斥恢复前后对账 | [ContinuityLiveTests.cs](../../tests/k-spider-admin-tests/Live/ContinuityLiveTests.cs) 中 ConflictingRoundsPreserveAttemptUntilCancelled 核对启动前后两种状态，取消多余任务后只下行一次 |
| 41 | 旧稿重试占满加工批次。每批 100 条，12100 条旧失败和一条新稿，模拟 125 轮仍无新结果 | [ContinuityLiveTests.cs](../../tests/k-spider-process-tests/ContinuityLiveTests.cs) 中 BothQueuesAdvanceUnderPressure 逐轮核对两类处理量，FairCycleSharesAndBorrowsSlots 验证单条轮转和借用 |
| 42 | 并发重放失败漏计。两条重放同时等待同一详情，作业失败合计 2，文章仅 1 | [ContinuityLiveTests.cs](../../tests/k-spider-process-tests/ContinuityLiveTests.cs) 中 ConcurrentReplayCountsEveryFailure 核对排队和独立重放的同版计数、退避及换版重置 |
| 43 | 内置首屏失败被旧报告遮蔽。内置列表 503 后仅有前次完成报告 | [ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 中 NativeFirstPageFailureRecordsProgress 核对三种写入模式下的读取与解析失败，历史报告对照见 [recovery.spec.ts](../../web/tests/recovery.spec.ts) |
| 44 | 长期待办缺少年龄告警。仍有新增时 1000 条待办积压 15 天 | [ContinuityLiveTests.cs](../../tests/k-spider-admin-tests/Live/ContinuityLiveTests.cs) 中 RecentSuccessDoesNotMaskBacklog 核对默认和自定义阈值、暂停渠道及分类统计 |
| 33 | 超大限流响应丢失等待期限。429 要求等待 1200 秒，响应体超过 8 MiB 后仅记录 60 秒 | [ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 中 OversizedRateLimitPreservesHeadersAcrossNodes 核对另一节点的请求次数与期限 |
| 34 | 已识别的验证页未进入共享冷却。三个网关顺序读取同一 200 验证页，发送三次且共享冷却为零 | [ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 中 ChallengePublishesCooldownBeforeNextNode 核对三次派发仅首次发送详情请求 |
| 35 | 历史冷却主机占住队首。三轮后待办增至四条，健康主机详情请求为零 | [ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 中 ColdHistoryYieldsWithoutLosingPosition 分别构造 1 条和 40 条积压，核对其他主机产出和到期回填 |
| 36 | 重复中间页被当作终页。三页规则只请求两页，第三页另有 50 个新键 | [ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 中 DuplicateMiddlePageAndRejectedWriteHaveDistinctReports 核对完整三页的去重与写入计数 |
| 37 | 存储拒写缺少失败页。第二页约束拒写后保留首页，failed_page 缺失 | [ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 中 DuplicateMiddlePageAndRejectedWriteHaveDistinctReports 核对回滚原因、失败页与已提交结果 |
| 38 | 管理端重叠建单。两个调度器初始化后先后扫描，得到两个 pushed 任务 | [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 中 OverlappingAdminsRespectTaskAndProgress 覆盖短任务、手动触发和并发调度 |
| 30 | 详情首行持续拒写，重派两次后仍有 6 条资源、0 条详情 | [DetailWritesLiveTests.cs](../../tests/k-spider-crawler-tests/DetailWritesLiveTests.cs) 中 DetailRejectionYieldsAndPausesPerInput 验证后续条目提交、暂停和恢复 |
| 31 | 新浪登记响应首页有 50 个不同链接，第二页 503 后未保存任何资源 | [DiscoveryLiveTests.cs](../../tests/k-spider-crawler-tests/DiscoveryLiveTests.cs) 中 FailedPagePreservesSavedLinksAcrossRedispatch 验证滚动前已保存链接可在重派后补齐 |
| 32 | 详情返回 429 后换节点提前请求，冷却期内未发出的请求消耗内容重试次数 | [HostCooldownLiveTests.cs](../../tests/k-spider-crawler-tests/HostCooldownLiveTests.cs) 中 SharedCooldownDoesNotChargeUnsentDetails 核对请求次数与失败归属 |
| 27 | 锁定依赖触发联网审计，日常验证与推送检查不一致 | 冻结安装和共用审计入口见 [0030-release-gates.md](../20-adr/0030-release-gates.md)，远端结果见 [roadmap.md](roadmap.md) M8.1 |
| 28 | 滚动列表的新增条目超过详情名额时，下一轮可能找不到上轮未保存的链接 | [0018-discovery-queue.md](../40-specs/0018-discovery-queue.md) 覆盖翻页、列表滚动和重启后的回填 |
| 29 | 每轮只取一条时，反复覆盖置顶项会挤占旧待办 | [DiscoveryLiveTests.cs](../../tests/k-spider-crawler-tests/DiscoveryLiveTests.cs) 中 OlderPendingPrecedesRefreshedPinnedItem 复现旧版再次领取编号 1，修复后先领取等待更久的编号 2 |
| 20 | 增量加工单行拒写导致健康行和心跳一起回滚 | [ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs) 覆盖多行隔离、重启、退避、暂停与换版 |
| 21 | 历史待办的域名或适配器不匹配导致新详情不推进 | [ResourceSnapshotLiveTests.cs](../../tests/k-spider-crawler-tests/ResourceSnapshotLiveTests.cs) 核对跳过与补齐，[RecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/RecoveryLiveTests.cs) 核对选点 |
| 22 | 重复覆盖被误认为持续新增，异常页可能被采集 | 多轮统计与拦截用例见 [0017-continuity.md](../40-specs/0017-continuity.md) |
| 23 | 执行快照损坏导致互斥长期占用，缺少代次时重派有风险 | [ReconciliationServiceTests.Ownership.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Ownership.cs) 区分到期终结与人工处置 |
| 24 | 启动检查漏列或类型漂移，探活不能证明业务可用 | 结构回归见 [SchemaLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchemaLiveTests.cs)，业务检查见 [testing.md](../30-guides/testing.md)「发布演练」 |
| 25 | 发布缺少非入口文件、恢复内容等长变化均可能漏检 | 整包切换与恢复副本回归见 [testing.md](../30-guides/testing.md)「发布演练」 |
| 17 | 发布目录缺少程序集或单元时仍可切换 | [test-release.sh](../../scripts/test-release.sh) 验证缺件拒绝且版本指针不变 |
| 18 | 采集节点持续连接使管理端优雅停机超时 | [0011-node-access.md](../40-specs/0011-node-access.md)「验收结论」记录带流停机与跨机重连 |
| 19 | HTML 重新序列化可能改变原始属性与空白 | [RuleTests.cs](../../tests/k-spider-crawler-tests/RuleTests.cs) 校验采集的条目是原响应的连续字节 |
| 13 | 首渠道建单拒写会让后续渠道持续挨饿，提交应答丢失会留下未知占用 | [TaskRetryApiTests.cs](../../tests/k-spider-admin-tests/TaskRetryApiTests.cs) 覆盖单项拒写、未知提交、全库错误与取消，恢复查询见 [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) |
| 14 | 单节点在线但不持有任务时无限占用渠道，串行探测拖慢后页 | [ReconciliationServiceTests.Probes.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Probes.cs) 覆盖并发界限、探测结果与旧代次冲突，[ReconciliationServiceTests.Ownership.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Ownership.cs) 核对执行到期 |
| 15 | 拒写的区间重放持续排在队首，原文更新后还可能阻塞增量 | [ArticleTests.cs](../../tests/k-spider-process-tests/ArticleTests.cs) 核对存储退避、版本隔离、后续重放和增量健康行 |
| 16 | 失败刷新新鲜度，旧正文仍显示成功，混合截断历史后找不到重放，缺列时仍启动 | 逐项核对与复现实验见 [0015-recovery.md](../40-specs/0015-recovery.md)「验收结论」 |
| 9 | 清理终态历史后重启会重复判定到期 | 2026-12-23 [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 验证月初运行、清理历史及重建缓存后 12 日不补跑，下月仍到期。规则见 [distributed.md](../10-architecture/distributed.md)「调度进度」 |
| 11 | 单节点执行失败后没有其他节点重派，持续占用渠道互斥 | 2026-12-23 [ReconciliationServiceTests.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.cs) 覆盖单节点冷却、重试上限和失联隔离。规则见 [distributed.md](../10-architecture/distributed.md)「重派与取消」 |
| 3 | 加工结果缺少展示入口 | 2026-12-23 文章查询、详情及原文定位见 [0014-operations.md](../40-specs/0014-operations.md)「验收结论」 |
| 8 | 首批任务无法重派时，后续任务永久等不到对账 | 2026-12-23 按 [admin.md](../10-architecture/admin.md)「对账与节点判死」续读并隔离异常行。[ReconciliationServiceTests.Paging.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Paging.cs) 覆盖跨页和回绕，[ReconciliationLiveTests.cs](../../tests/k-spider-admin-tests/Live/ReconciliationLiveTests.cs) 验证同微秒记录和前页状态变化 |
| 10 | admin 异常退出后旧在线镜像未更新 | 2026-12-23 [NodeRecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/NodeRecoveryLiveTests.cs) 验证遗留在线行、原有墓碑和已重连节点，修复范围见 [admin.md](../10-architecture/admin.md)「启动与监听」 |
| 12 | 历史任务的非法渠道编号或失败计数导致调度恢复、对账或总览失败 | 2026-12-23 [OverviewLiveTests.cs](../../tests/k-spider-admin-tests/Live/OverviewLiveTests.cs) 验证超出 bigint 的编号、空编号和错误计数，[ReconciliationServiceTests.Paging.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.Paging.cs) 验证跳过坏行 |
| 5 | 缺少多节点断线与重派演练 | 2026-12-23 在独立 PostgreSQL 与两个 TLS 调度流上验证，范围与限制见 [0011-node-access.md](../40-specs/0011-node-access.md)「验收结论」 |
| A | 文档引用漂移只能靠人工审计 | 已加 [check-doc-references.mjs](../../scripts/check-doc-references.mjs)：链接、行内路径、链接文字、章节引用、目录链接与措辞统一由 verify 拦截 |
| B | 同一事实在多处写成正文，副本会漂移 | 已在 [docs/README.md](../README.md)「写作原则」立「一处编写，其余引用」，并加 [check-doc-duplication.mjs](../../scripts/check-doc-duplication.mjs) 拦截精确重复行 |
| C | 目录索引、状态块、ADR 章节、代码块语言只有约定没有守卫 | 已加 [check-doc-structure.mjs](../../scripts/check-doc-structure.mjs)，覆盖状态块/日期、目录索引、ADR 必备章节、架构骨架、标题编号与代码块语言 |
| D | 状态词表多处、索引状态与正文状态可能不一致 | 已统一到 [docs/README.md](../README.md)「文档状态」，并加 [check-doc-status.mjs](../../scripts/check-doc-status.mjs) 从示例行读取词表、校验索引与分组 |
| E | 文档检查脚本单文件过大，解析规则会在新检查项之间漂移 | 已拆为引用/重复/结构/状态四个脚本，共用 `scripts/lib/` 的扫描范围、引用解析与文档模型 |
| F | `30-guides/` 沿用了架构文档的七段骨架，指南出现「数据与接口」「配置」等不自然章节 | 已改为指南自己的结构（环境/命令/端口/步骤/门禁/相关文档）；八段骨架只约束 `10-architecture/` |
| G | 技能清单路径与 schema 在检查脚本和同步脚本里各写一份 | 已抽到 `scripts/lib/skills-manifest.mjs`，统一路径、schema、读取、构造与序列化；检查与同步共用 |
| H | 文档索引与引用可达性会把代码块里的示例链接当成真实登记 | 已在 `scripts/lib/doc-model.mjs` 统一跳过 fenced code；`referencesOf`、`indexRows` 与章节标题校验同时生效 |
| I | 文档体系偏契约，缺少可执行工程门禁与规格驱动 | 已在路线图补充 M1.5 工程基座加固计划，并补充 [testing.md](../30-guides/testing.md)「当前门禁与目标门禁」、v2 测试接入要求、[definition-of-done.md](../50-ai/definition-of-done.md)「当前阶段特别说明」、协作与提示模板，并新增 [0001-auth-login-users.md](../40-specs/0001-auth-login-users.md) 规格草案；门禁实现按 M1.5 继续 |
| J | 没有本地 `stop.sh` / `dev.sh`，后台进程收尾靠手工 | 已补 [dev.sh](../../scripts/dev.sh) / [stop.sh](../../scripts/stop.sh)：按端口定位并复查释放；规则见 [dev-workflow.md](../30-guides/dev-workflow.md)「后台进程收尾」 |
| K | `verify.sh` 的 SDK 提示与 `global.json` 不一致 | 已把提示改为“版本由 `global.json` 锁定”，不再写死 `10.0.300+`；判据仍以 `global.json` 为准 |
| L | v1 测试依赖树存在已知漏洞（`MySqlConnector` 2.2.5 / `System.Security.Cryptography.Pkcs` 8.0.1） | 已用 CPM 传递依赖钉版升级到 2.6.1 / 8.0.2；v1 测试 227 通过。来源 GHSA-473q-m89c-ghf8 / GHSA-846f-f764-76mx / GHSA-2fmv-rv2c-59x7 |
| M | v2 前端 / CI 门禁弱于文档治理 | 已补 ESLint / Prettier / Vitest / 体积预算、CI `pnpm audit`、测试报告上传与按域并行；决策见 [0006-frontend-static-gates.md](../20-adr/0006-frontend-static-gates.md) 与 [0007-ci-parallel-jobs.md](../20-adr/0007-ci-parallel-jobs.md) |
| N | 前端依赖审计发现已知漏洞（Vite 7.3.6 / source-map-js 1.2.1 / minimatch <11.0.1） | 已升级 Vite 7.3.7，并在 `web/pnpm-workspace.yaml` 钉 `source-map-js` / `minimatch`；`pnpm audit` 0 漏洞 |
| O | HTTPS 推送在修改 `.github/workflows/` 时被拒绝 | 已将 `origin` 改为 SSH 并成功推送；PAT 不再保存在 `.git/config`，建议仍轮换该 PAT |
| P | `src/k-spider-grpc/` 尚未创建 | 项目与测试已接入解决方案，版本边界见 [0023-schedule-v1.md](../20-adr/0023-schedule-v1.md) |
| Q | CPM 中声明了未引用的 `Npgsql` 版本 | 已确认 admin 数据访问选型：linq2db 6.5.1 + Npgsql 9.0.3（[0011-admin-data-access-linq2db.md](../20-adr/0011-admin-data-access-linq2db.md)）；admin 已补引用，`Npgsql` 不再悬空 |
| R | 前端构建产物尚未接入 admin 托管 | admin 已实现 `wwwroot` 静态托管、静态资源缓存与 SPA fallback；`build-web.sh` 继续复制产物。同源页面回归见 [real-backend.spec.ts](../../web/tests/live/real-backend.spec.ts) |
| S | 重派/放弃 SQL 状态集合缺 `running`，死节点上的 running 任务永远无法重派或放弃，渠道互斥被永久占住 | 状态机与 [distributed.md](../10-architecture/distributed.md)「重派与取消」允许探测判死后 running → pushing / abandoned，但 `PostgresTaskRepository` 两处条件更新的 WHERE 只覆盖 pushing / push_failed / run_failed / pushed；Fake 仓储不检查状态导致单元测试掩盖漂移。已把 SQL 状态集合改为从 `AdminTaskStatus` 枚举派生（与状态机同源），Fake 镜像条件更新与 extra 合并语义；补 4 条离线回归用例（先红后绿）与 2 条 running 重派/放弃 Live 用例；Live 已于 2026-12-15 在开发库（真实 PostgreSQL）执行通过 2/2 |
| 8 | 页面级 302 未实现：未登录访问受保护页面返回 SPA shell 而非服务端重定向 | 所有者决策用户系统暂缓、移除全部用户控制（[0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)）；页面 302 差异随认证移除消解，控制台匿名可访问，规格 0001 取消。未来用户系统回归时按 [auth.md](../10-architecture/auth.md)「未登录行为」契约实现页面拦截 |
| 9 | 渠道管理页面与规格 0003 存在验收缺口（暂停无二次确认、无分类树/分类筛选、缺 schedule 摘要） | 已补齐：列表与详情暂停均需二次确认（确认前不发请求）、分类树 + 分类筛选写入 URL、schedule 摘要列；离线 E2E 与组件测试覆盖新交互。规格 0003 于 2026-12-14 按所有者指令以当前实现正式确认，转为已实现；「暂停不隐式取消在跑任务」与 409/404 错误码一并确认 |

## 如何新增条目

1. 先在对应权威文档中确认行为是否符合既有约定 —— 有些「问题」其实是没读文档；
2. 填写可复现的证据（命令 + 输出，或最小复现步骤），不要只写「有问题」；
3. 修复后把条目从「开放中」移到「已处理」，在「结论」列写清最终怎么定的；涉及结构性决策时补 ADR 并在此引用编号。
