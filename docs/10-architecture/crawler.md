# k-spider-crawler 技术文档

> 状态：已确认
> 最后更新：2026-12-31

本文定义抓取服务的分层、适配器边界、抓取流程、反爬与数据访问；模块状态见根
[README.md](../../README.md) 状态表。数据模型、调度与平台架构见本文「相关文档」。

## 定位与职责

原始数据的抓取：按 admin 派发的任务包执行渠道轮次，把列表条目与详情原始载荷写入 `data_source` / `data_detail`，不在采集侧做业务解析。源差异知识只落在 adapter + parser，其余各层保持领域无关。

## 结构与约定

### 分层

分层关系：**执行 → 实现**——channel 绑定任务（哪个渠道）、engine 执行（一轮怎么跑）、adapter 实现（这个源怎么抓）。

| # | 层 | 职责 |
|---|---|---|
| 1 | hosting | 服务启动与运行控制：初始化、`Connect` 到 admin、心跳与重连、系统信号监听、配置读取 |
| 2 | channel | 渠道任务绑定：加载任务冻结的执行参数并复核渠道状态、管理本轮运行状态——不发现渠道、不自行定时、不亲自抓取 |
| 3 | engine | 抓取引擎：轮次推进（列表轮 / 详情回填轮）、游标与翻页控制、`exec_status` 流转、重试——通用机制，不含单源知识 |
| 4 | adapter | 源适配器：source / detail 的抓取实现（URL 拼装、签名、请求构造）——源差异知识的唯一落点 |
| 5 | parser | 最小解析：`record_key` 预映射、详情抓取目标——深解析归 process |
| 6 | kernel | 抓取内核：HttpGateway 唯一 HTTP 出口、反爬验证（识别/通过/策略）、按源限流与失败冷却；所有 adapter 必须经 Gateway 发请求，不得自建 HttpClient |
| 7 | common | 通用工具：无业务语义、无状态才进 |
| 8 | repository | 数据访问：连接管理、按 `write_mode` 三模式入库、双键水位——数据库操作全部封装于此 |

### 适配器契约

[ChannelBindings.cs](../../src/k-spider-crawler/Channel/ChannelBindings.cs) 按列表和详情编码创建端点及解析器。轮次窗口与派发身份留在 [ChannelRound.cs](../../src/k-spider-crawler/Channel/ChannelRound.cs)，解析器只接收本次输入和规则。

- source adapter（渠道列表抓取）、detail adapter（资源详情抓取）、parser（最小解析）；
- 线程安全与无状态：游标与页状态走参数/返回值，不用可变实例字段；
- 代码注册表按编码取用，未知编码加载即抛（fail-fast）；渠道行存 `source_adapter` / `detail_adapter` 编码；目录登记规则见 [data-model.md](data-model.md)；
- 列表全文采用下文的专用配对，其他来源不得凭适配器同名推断已经取得详情。

保存渠道和恢复任务时，[ChannelExecution.cs](../../src/k-spider-grpc/ChannelExecution.cs) 检查快照版本、写入模式和预算，再由 [AdapterRules.cs](../../src/k-spider-grpc/AdapterRules.cs) 校验角色配对及来源限制。节点按适配器目录绑定解析器。来源键前缀和规范地址由列表解析器给出，统计局的两种入口共用 [ReleaseParser.cs](../../src/k-spider-crawler/Parser/ReleaseParser.cs)。键的组成见 [data-model.md](data-model.md)「record_key」。

节点上报的编码集合不区分角色。统计局预设省略规则时仍要求列表与详情各用对应编码。未登记的声明式组合、反填或借用保留编码的组合不能按历史私有适配器处理。旧节点自有的无规则配对仍按 [distributed.md](distributed.md)「渠道任务执行配置」匹配节点。

### 代码注册与同步

启动时仅扫描 crawler 自身程序集的非抽象实现。[0016-adapter-registry.md](../20-adr/0016-adapter-registry.md) 约定实现用 `CrawlerAdapter` 声明 Code、Type、Name、ParserCode，可选 Description、ParameterHelp，作用于匹配角色的 ISourceAdapter 或 IDetailAdapter。解析器实现 ICrawlerParser 并标注 CrawlerParser 编码。解析器可复用。注册前验证重复编码、类型匹配、必填项及解析器存在性，按编码解析实现类型，未知编码直接失败。

[AdapterDeclarations.cs](../../src/k-spider-crawler/Adapter/AdapterDeclarations.cs) 一次收集声明，核对角色后再解析跨类型引用，扫描顺序不影响绑定。[AdapterRegistry.cs](../../src/k-spider-crawler/Adapter/AdapterRegistry.cs) 只发布全部绑定成功的不可变目录。采集端专用编码集中在 [AdapterContracts.cs](../../src/k-spider-crawler/Adapter/AdapterContracts.cs)，跨服务编码沿用共享定义，适配器无需引用解析器实现。无规则的统计局详情由 `ChannelBindings.Detail` 核对详情角色后，用同一个解析器还原地址并验证正文。

验证通过后按编码排序，在单一事务内条件写入目录，规则见 [data-model.md](data-model.md)「适配器与枚举」。空清单不连接数据库。配置缺失、同步或校验失败时阻止启动。部署命令与正常启动共用此流程，命令见 [dev-workflow.md](../30-guides/dev-workflow.md)。注册消息从同一份清单生成，供执行节点开启 Connect 时作为首帧使用。仅运行目录同步的进程不占用调度名额。

## 核心流程

### 首条渠道

按 [0017-stats-channel.md](../20-adr/0017-stats-channel.md)，`stats.zxfb.list` 读取 https://www.stats.gov.cn/sj/zxfb/ 首页，`stats.zxfb.detail` 仅访问同站同栏发布稿。无需额外参数。按列表顺序去重，留存每个链接所在的原始 li。详情从该条目重新解析目标，验证正文容器非空后保存完整响应。链接规则见 [data-model.md](data-model.md)。

一次列表任务依次完成发现、入库、回填。列表和详情预算见本文「渠道采集规则」，skip 跳过已有键后再取上限。回填从本渠道待办、上轮中断和到期失败的资源中取数，成功后清除错误。详情结构无效或单篇已移除时，记录失败并继续下一篇，批末回报轮次失败。每条资源在同次派发至多尝试一次，内容失败按分钟指数退避，最长一小时。仅发送普通公开请求，同一主机串行，节点内请求至少间隔一秒，拒绝跳转，遇限流或不可用时遵守 Retry-After 并停止本轮对该主机的请求。下文抓取内核的其他机制属于目标设计。

### 渠道采集规则

[0018-channel-execution.md](../20-adr/0018-channel-execution.md) 在 `channel.extra.crawl` 定义下列对象。通用列表 `web.html.list`、`web.json.list` 可与 `web.html.detail`、`web.json.detail` 自由组合，必须提供规则。原统计局组合可省略规则，沿用首页默认行为。配置后仍限制为统计局同栏目稿件。

| 键 | 值与约束 |
| --- | --- |
| list_url | 必填，第一页完整 HTTPS 地址，使用 GET |
| item_path | 必填，列表页中的 HTML 条目选择器或 JSON 数组路径 |
| link_path | 必填，条目内的 HTML 链接元素选择器（自身用 `.`）或 JSON 字段路径 |
| link_attribute | HTML 链接属性，默认 href。JSON 列表省略 |
| detail_host | 允许的详情域名，省略时与列表同站；相对链接按实际列表页解析 |
| detail_path | 必填，详情中必须存在且非空的 HTML 正文选择器或 JSON 路径 |
| max_pages / page_url | 页数 1–20，默认 1。多页时指定与入口同站、含一个 `{page}` 的模板，第二页起从 2 递增 |
| batch_limit | 详情请求上限，可选正整数 1–10000，省略沿用 admin 默认值。未设置独立列表上限时也限制列表写入 |
| discovery_limit | 仅 skip 允许，可选正整数 1–10000。对本轮合规、去重、排除已有键后的列表候选按发现顺序取上限，原文先落库，超出详情名额的部分留待后续轮次 |
| timeout_seconds / interval_ms | 单次请求超时 1–30 秒，默认 30；同一主机请求间隔 1000–60000 毫秒，默认 1000 |

HTML 使用空格分隔的后代选择器，支持标签、单个类或 ID 及其与标签的组合。JSON 用点分属性路径，根为 `$`，可用数字段访问数组元素。详情检查只决定是否入库。列表按页面顺序去重，翻页终止条件见本文「持续采集和回填」。每轮列表响应和保留条目分别累计最多 32 MiB，最多一万条不同链接。

部署方在 crawler 设置 `Crawler:AllowedHosts` 域名数组，默认允许 www.stats.gov.cn。仅允许精确匹配的 HTTPS 默认端口公开域名，不允许凭据、IP、localhost、跳转或任意脚本。列表和详情域名都须在节点允许范围内。不得在 URL 或规则里放密钥。节点仍执行主机冷却。直连前检查 DNS 结果并绑定到已校验地址。仅在确认本机使用透明 DNS 映射时可在部署侧启用 `Crawler:AllowFakeIp`（默认关闭），额外接受 198.18.0.0/15 映射。域名白名单与证书校验仍生效，渠道不能修改该开关。

财经来源复用通用规则。新浪滚动用 JSON 列表与 HTML 详情，每经头条用 HTML 列表和详情。具体规则以 [news-presets.json](../../web/src/features/channels/news-presets.json) 为准，仅供显式填入，域名仍须由部署方允许。

按 [0028-news-sources.md](../20-adr/0028-news-sources.md)，两个新增列表都要求规则且只能配套 `web.html.detail`，沿用 [data-model.md](data-model.md)「record_key」中的通用网页算法和规则快照。列表与详情必须同站。节点需同时报告列表、详情能力及域名。站点路径限制在发现与回填时都生效。

- `csrc.news.list` 限 www.csrc.gov.cn，仅取总会要闻及其图片稿栏目 c100028、c106311 的静态稿件，保留原栏目路径，不将日期出现在标题内的交易周报当作要闻。
- `ths.today.list` 限 news.10jqka.com.cn，按日期和文章编号识别详情。只对该站匹配的默认端口 HTTP 文章链接在解析时改成 HTTPS，绝不发起明文请求。列表支持 UTF-8 和 GBK，保留来源编码的条目字节。详情沿用 UTF-8。

### 配对 JSON 文章

按 [0045-json-article-sources.md](../20-adr/0045-json-article-sources.md)，仅接受 [news-presets.json](../../web/src/features/channels/news-presets.json) 对应的固定首页、字段和域名组合。两段能力及所需主机必须同时属于同一节点。第一轮限首页，间隔、超时、批量和追新预算沿用现有规则。

- 华尔街见闻免费文章使用 `wscn.article.list` 和 `wscn.article.detail`。仅选普通布局、明确免费、公开链接与编号一致的稿件。列表和回填都检查，详情再次拒绝付费标记。
- 东方财富财经导读使用 `eastmoney.news.list` 和 `eastmoney.news.detail`。只取栏目 344，以数字稿号构造 HTTPS 详情接口，不访问列表给出的展示地址。请求时间参数不参与键计算。

按 [data-model.md](data-model.md)「record_key」使用规范接口地址和通用网页键。列表项保存原始 JSON 片段，详情保存完整响应。响应业务状态、编号、标题与正文缺一不可。访问限制沿用共享许可与冷却，普通坏稿按现有失败路径处理。

### 列表轮

admin 派发列表轮任务后，engine 按 [distributed.md](distributed.md)「渠道任务执行配置」读取本轮参数；source adapter 拉列表；parser 做最小解析（`record_key` 预映射、详情抓取目标）；repository 按渠道 `write_mode` 写入 `data_source`。

### 列表轮内的详情回填

由同一个任务按 `data_source.exec_status` 取待回填行；detail adapter 抓详情；repository 写入 `data_detail`；行存在即详情已抓取，`exec_status` 落成功。

### 其他来源的目标设计

- 翻页控制：自适应停止（翻到存量区间即停）、停机回补上限、每轮批量上限，参数来自渠道 `extra`；
- 多栏目：栏目号/频道参数/伪栏目由 adapter + `channel.extra` 表达，不新增表结构；
- 两段回填：目标态只保留“列表 → 详情”两段；v1 的三段历史不再作为目标契约。

### 异常与重试

按 [0035-queue-progress.md](../20-adr/0035-queue-progress.md)，HTTP 200 的载荷在释放许可和交给列表或详情解析器前检查。依据页面标题、验证控件或专用脚本等明确特征识别已登记的限制页，JSON 接口返回 HTML 时同样生效。正文提及验证或单纯格式错误不触发此判定。命中后拒绝入库，按 [distributed.md](distributed.md)「采集故障与主机冷却」处理。

[SourceFailure.cs](../../src/k-spider-crawler/Kernel/SourceFailure.cs) 区分地址策略拒绝、DNS、连接、证书、超时、响应限制与 HTTP 状态码，不向任务暴露请求参数和底层异常原文。同主机冷却期间返回剩余等待时间和首次失败的脱敏原因，重复点击不会延长冷却期。透明代理排查见 [getting-started.md](../30-guides/getting-started.md)「使用通用采集规则」。

接单与写入的整轮到期检查见 [distributed.md](distributed.md)「对账」。读取任务时由数据库计算剩余时间，节点据此取消请求和限速等待。即使 admin 断线也能释放执行名额，终结状态仍由 admin 对账写入。按渠道粒度兜底；本轮失败由 admin 对账或下一轮任务包重派，见 [distributed.md](distributed.md)。数据访问异常（`KDbException`）与数据本身失败分开：前者不消耗重试计数。

## 数据与接口

### 数据访问

- 连接管理、DDL / migration 幂等执行、按 `write_mode` 三模式入库、批量写入集中在 repository；规则唯一权威见 [data-model.md](data-model.md)，实现约定见 [AGENTS.md](../../AGENTS.md)；
- 增量消费见 [process.md](process.md)；crawler repository 只负责写入并正确刷新 `update_time`，不得依赖数据库默认值替代更新；
- 数据访问异常包 `KDbException`，不与数据失败混用重试计数。

[RoundRepository.cs](../../src/k-spider-crawler/Repository/RoundRepository.cs) 统一核对派发代次并管理批次事务。只有批内失败且显式回滚成功才标记 `RolledBack`。提交异常保留驱动错误，不能据此断言失败页。[AdapterCatalog.cs](../../src/k-spider-crawler/Repository/AdapterCatalog.cs) 的登记和 [HostCooldown.cs](../../src/k-spider-crawler/Repository/HostCooldown.cs) 的许可抢占也分开处理执行与提交，提交阶段出错不能当作锁繁忙继续抢占。回滚本身失败时按 [system-overview.md](system-overview.md)「事务故障」处理，不设失败页。

按写入阶段查找实现时，列表、同页全文和页进度见 [ListWrites.cs](../../src/k-spider-crawler/Repository/ListWrites.cs)，详情领取、归还与内容失败见 [DetailQueue.cs](../../src/k-spider-crawler/Repository/DetailQueue.cs)，回填成功、单行拒写和隔离退避见 [DetailWrites.cs](../../src/k-spider-crawler/Repository/DetailWrites.cs)。

### 抓取内核

- [HttpGateway.cs](../../src/k-spider-crawler/Kernel/HttpGateway.cs) 是唯一 HTTP 出口。列表和历史详情都由引擎传入派发身份和 `IHostPermits`，等待结束后复核归属。`GetLocalAsync` 仅供无数据库的解析测试使用。
- [HostGate.cs](../../src/k-spider-crawler/Kernel/HostGate.cs) 管理每个主机的排队与最小间隔。一次许可覆盖发送和载荷检查，先由仓储归还共享许可，再释放本机信号量。跨节点占用和冷却见 [distributed.md](distributed.md)「采集故障与主机冷却」。

以下为目标设计，尚未纳入 v2 采集路径。

- 反爬验证：Detector（纯判定注册表，越具体越靠前）→ Solver（代价升序）→ Policy（按源放行集）；
- 识别：HTTP 门禁（403/401/412/429/503+Retry-After/3xx）、Cloudflare 类 JS 挑战、JS cookie 门禁（加速乐/阿里云盾/瑞数类）、浏览器检查页、验证码（滑块/图形/短信）、载荷级风控（200 但 envelope 报风控）；
- 通过：浏览器过挑战导出 cookie 回放 HTTP 链路（默认放行）；滑块按源显式放开；图形/短信只识别并升级告警；
- 会话与克制：会话按主机缓存复用、CookieContainer 回放（不手动拼 Cookie 头）、同主机串行、失败冷却、按源策略（放行集合可追加/收窄/关闭）；
- 防误判：内容型识别器只对 HTML 生效、风控词只扫 envelope、中文泛词需配合表单元素、词表不放中性词；
- 平台能力：全局限流器（按源令牌桶）、代理池（插件位）、浏览器渲染服务（按需启动）。

### 数据源

能力清单见 [features.md](../00-overview/features.md)「数据源清单」，本文不重复维护源清单。

### 持续采集和回填

领取顺序见 [data-model.md](data-model.md)「历史回填等待」。首轮领取时固定本轮数据库时间上界，按排队时刻和编号向前续取，退避在扫描期间到期的行留待下轮。领取时跳过其他事务锁定的资源行，不改其排队位置或失败次数，后续轮次按原顺序补领。成功核对但没有新键的列表仍处理积压。

依据 [0032-crawl-recovery.md](../20-adr/0032-crawl-recovery.md)，配置规则的 skip 列表逐页提交。内置入口三种写入模式均按单页报告，同样记录首屏错误。去重、扫描字节和保存预算跨页累计，仅新写入的键消耗保存名额。除 [distributed.md](distributed.md)「快讯任务断点」约定的同任务续读外，重派和手动重试从首页重新核对，各次派发独立使用快照预算。覆盖与追加仍按原窗口整批写入。

按 [0033-crawl-continuity.md](../20-adr/0033-crawl-continuity.md)，中间页全是重复键仍继续翻页。达到配置页数、后续页无合规条目或达到扫描上限时结束。首屏没有合规条目仍报错。读取、解析失败或明确回滚时记录失败页并保留已提交页，提交结果未知时不得猜测失败页或覆盖已提交的报告。存储异常停止本轮。

[RoundEngine.cs](../../src/k-spider-crawler/Engine/RoundEngine.cs) 通过 [ListWrites.cs](../../src/k-spider-crawler/Repository/ListWrites.cs) 在新事务中复核归属和已提交页数。补记成功后按原异常处理，取消或失去派发归属直接退出。补记也遇到存储故障时，以 `KDbException` 中止回填，沿用 [system-overview.md](system-overview.md)「事务故障」的双异常记录方式。外层 `RolledBack` 只反映原页写入，补记事务的结果单独保存在 `RecordingError`。[NodeJobs.cs](../../src/k-spider-crawler/Hosting/NodeJobs.cs) 在日志中展示两侧异常类型，任务报告仍只写存储失败摘要。

详情回填由 `RecordDetailFailureAsync` 处理请求、解析和缺域名异常。若 [DetailQueue.cs](../../src/k-spider-crawler/Repository/DetailQueue.cs) 计罚、原位归还或标记等待能力时也发生存储故障，沿用上述双异常记录方式，立即中止本轮。首因来自事务外，只有登记异常保存自身回滚标志。原资源保留已提交的领取状态，后续持有派发权的任务可接管。缺适配器时没有前置异常，推迟失败只报告该次存储故障。取消或失去派发权仍直接退出。

内置和规则列表使用 skip 时，读取或解析受阻只允许回填其他主机的合规资源，仍报告列表失败。

[DetailFetcher.cs](../../src/k-spider-crawler/Engine/DetailFetcher.cs) 从资源快照还原请求地址并复核主机能力。[BackfillProgress.cs](../../src/k-spider-crawler/Engine/BackfillProgress.cs) 按单条落库结果累计预算。内容失败与写入隔离均占详情名额。批末保留列表中断或最早的主机故障，其次报告写入隔离、内容失败。取消、派发失效或整笔存储失败立即结束。

详情写入只对单条数据、约束和显式拒写错误隔离，继续处理健康资源，批末报告故障。连接、提交、任务统计失败和取消不判作单行拒写。领取排除暂停或仍在等待的当前输入。

请求前须取得共享许可。遇到冷却时保留原期限。冷却、解析域名失败或连接前地址策略拒绝均不消耗内容重试次数。[SourceFailure.cs](../../src/k-spider-crawler/Kernel/SourceFailure.cs) 根据 HTTP 错误类别或连接回调内层的套接字错误识别 DNS 解析失败，诊断和扣次共用判据。

共享状态不可核对时禁止访问。释放异常使用原令牌最多再补记两次，已提交的响应不得刷新等待期限。失联保护与恢复编号见 [distributed.md](distributed.md)「采集故障与主机冷却」。先读取响应头，保留响应头中的等待要求至载荷检查完成。正常成功和普通内容格式错误不触发主机等待。发送前的任务复核见 [distributed.md](distributed.md)「重派与取消」。成功正文仍受 8 MiB 和请求超时限制，主机许可覆盖来源限制判定。识别验证页或来源业务拒绝时发布冷却，记录实际请求的失败，停止本轮访问该主机。已在冷却的历史详情保留队列位置，跳过受阻主机后继续领取其他允许的资源。等待不占详情请求名额，实际发送计入名额。批末保留失败原因。隔离与恢复见 [distributed.md](distributed.md)「采集故障与主机冷却」。

旧资源按保存的适配器和详情目标核对节点能力。不能处理时记录等待原因并归还待办，不消耗内容重试或详情名额。同轮向前扫描，额外领取并归还的资源上限为 32 条。已识别的受阻主机在领取查询中避让，同主机剩余待办不逐条占用这个上限。后续领取过滤已知不兼容项，兼容时沿用原快照补齐。只允许部署方配置的域名。列表与详情分别在各自的写入事务记录产出，见 [admin.md](admin.md)「持续运行接口」。匹配异常提示页、空壳或不完整响应应停止相应内容的写入。

### 忙主机等待

轮次请求遇到本机信号量或共享许可持续占用时，等待到上限即让行。本机互斥等待最多 750 毫秒。共享许可按 200 毫秒间隔检查，累计达到 600 毫秒后不再重试。单次抢占事务另设最长 400 毫秒锁等待，保留更短的库内设置，只有确认回滚后才按占用处理。未发送不增加内容失败，不解除对方许可。保留最初排队位置，沿用跨主机回填与原始整轮期限。已知冷却、许可异常及发送前归属复核不变。

### 列表全文快讯

按 [0048-inline-flashes.md](../20-adr/0048-inline-flashes.md)，格隆汇 glh.live 与同花顺 ths.flash 各登记 .list 与 .detail 两种能力。限定同站固定预设、跳过重复、两页，整页入库，不允许独立发现预算。节点仍须同时声明两种能力和入口域名。固定规则见 [news-presets.json](../../web/src/features/channels/news-presets.json)。

格隆汇每页至多 15 条，按降序数字稿号取末条作为 liveId，请求时另带毫秒时间，非递减或重复游标拒写。同花顺每页至多 50 条，按页码翻页，只接受与 seq 对应的本站稿件链接。两者均要求成功业务状态、有效编号与非空公开正文，异常页不能越过。短页停止，详情不再请求。存储见 [data-model.md](data-model.md)「来源时间和快讯快照」。

## 配置

`Crawler:MaxConcurrentJobs` 限制每节点同时认领和执行的轮次，默认 4，范围 1 至 128。排队期间仍响应取消和探测，心跳负载包括等待项。执行前验证归属，释放名额后再唤醒下一项。同主机请求限制继续生效。

- crawler 的配置来源与优先级见 [AGENTS.md](../../AGENTS.md)。有适配器时使用 `Database:ConnectionString` 连接与 admin 相同的 PostgreSQL 库，环境变量为 `K_SPIDER__Database__ConnectionString`；
- 渠道实例参数（栏目号、窗口、批量上限、凭据引用名等）走 `channel.extra`；凭据只存 `credential_key` 引用，真实值由部署方环境注入；
- 已确认的通用字段见本文「渠道采集规则」，其余适配器参数须先确认；
- `Crawler:NodeToken` 与服务端共享，通过部署环境注入。远程地址必须使用 HTTPS，详见 [distributed.md](distributed.md)「监听端点」。
- `Crawler:AdminAddress` 为调度服务的 gRPC 地址，默认 `http://127.0.0.1:5095`；
- 渠道限速和批量见本文「渠道采集规则」。节点级统一覆盖这些限制的配置尚未确定。

## 测试与守门

- 通用测试约定（夹具 / Live / 门禁）见 [testing.md](../30-guides/testing.md)；
- 本服务分层：契约测试（离线）/ 夹具回归（真实响应）/ Live 连通性（门禁排除）；
- 注册、同步与首条渠道的测试在 `tests/k-spider-crawler-tests/`，实站验收见 [0007-stats-channel.md](../40-specs/0007-stats-channel.md)，过渡测试替换条件见 [testing.md](../30-guides/testing.md)「测试分层」；
- 适配器注册表、write_mode、水位刷新、`KDbException` 与重试边界必须有测试。

## 待确认事项

| 事项 | 说明 |
|---|---|
| `channel.extra` 其他键 | 栏目号、窗口、凭据引用等键名与类型（实现前确认） |
| 抓取配置键 | 节点级统一限流、冷却、批量覆盖策略 |
| 反爬策略细节 | 识别器特征、放行集合与告警阈值（随实现补齐） |

## 相关文档

- [system-overview.md](system-overview.md)、[data-model.md](data-model.md)、[distributed.md](distributed.md)：平台、数据与调度契约；
- [0008-grpc-contract-project.md](../20-adr/0008-grpc-contract-project.md)：admin / crawler 共用的 proto 与生成代码；
- [features.md](../00-overview/features.md)：数据源清单；
- [process.md](process.md)：下游消费方；
- [testing.md](../30-guides/testing.md)：夹具与 Live 分层。
