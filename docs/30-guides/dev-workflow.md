# 日常开发流程

> 状态：持续更新
> 最后更新：2026-12-24
本文范围：常用命令、端口、脚本行为、脚本选型、进程收尾、提交与推送、环境排错。首次环境准备见
[getting-started.md](getting-started.md)。

把日常开发中会反复用到的命令与约定集中到一处，避免 README、AGENTS 和各技术文档各写一份。
其他文档需要命令时链接本文，不复制命令块。

## 常用命令

| 目的 | 命令 |
| --- | --- |
| 构建后端 | `dotnet build k-spider-dotnet.sln` |
| 全量验证 | `./scripts/verify.sh` |
| 推送前联网验证 | `./scripts/verify.sh --audit`，审计范围见 [testing.md](testing.md)「当前门禁与目标门禁」 |
| 文档引用检查（单独跑） | `node scripts/check-doc-references.mjs` |
| 文档重复检查（单独跑） | `node scripts/check-doc-duplication.mjs` |
| 文档结构检查（单独跑） | `node scripts/check-doc-structure.mjs` |
| 文档状态检查（单独跑） | `node scripts/check-doc-status.mjs` |
| 技能清单检查（单独跑） | `node scripts/check-skills-manifest.mjs` |
| 后端格式校验 | `dotnet format k-spider-dotnet.sln --verify-no-changes --no-restore` |
| 后端格式修复 | `dotnet format k-spider-dotnet.sln` |
| 构建并同步前端产物 | `bash scripts/build-web.sh` |
| 前端校验闭环 | `cd web && pnpm verify` |
| 前端格式修复 | `cd web && pnpm format` |
| 前端开发服务器 | `cd web && pnpm dev` |
| v2 离线测试 | `dotnet test k-spider-dotnet.sln --configuration Release --filter "TestCategory!=Live"` |
| 后端 v1 过渡测试（排除 Live） | `dotnet test src/k-spider-test/k-spider-test.csproj --filter "TestCategory!=Live"` |
| 安装 Playwright 浏览器 | `pnpm --dir web exec playwright install chromium` |
| 前端 E2E | `cd web && pnpm test:e2e` |
| 前端 Live E2E（真实 admin + PG） | `cd web && pnpm test:e2e:live` |
| 启动 admin + web | `./scripts/dev.sh` |
| 构建后按路由核对实际加载的脚本和样式 | `node web/scripts/check-bundle-budget.mjs --routes` |
| 停止开发期进程 | `./scripts/stop.sh` |
| 启动 admin | `dotnet run --project src/k-spider-admin` |
| admin 核心测试（单独跑） | `dotnet test tests/k-spider-admin-tests/k-spider-admin-tests.csproj --configuration Release` |
| admin PostgreSQL Live 测试 | `K_SPIDER_LIVE_DB='<连接串>' dotnet test tests/k-spider-admin-tests/k-spider-admin-tests.csproj --filter "TestCategory=Live"` |
| 启动 crawler | `dotnet run --project src/k-spider-crawler` |
| 离线校验并列出编译进 crawler 的适配器 | `dotnet run --project src/k-spider-crawler -- --list-adapters` |
| 部署时同步目录后退出（连接设置见 [crawler.md](../10-architecture/crawler.md)） | `dotnet run --project src/k-spider-crawler --no-launch-profile -- --sync-adapters` |
| process 持续加工和消费重放 | `dotnet run --project src/k-spider-process -- --watch 30 --limit 100` |
| process 增量执行一批 | `dotnet run --project src/k-spider-process -- --limit 100` |
| process 重放详情 ID 10 到 20 | `dotnet run --project src/k-spider-process -- --replay 10 20` |
| process 数据库回归 | `K_SPIDER_LIVE_DB='<连接串>' dotnet test tests/k-spider-process-tests --filter "TestCategory=Live"` |
| v2 全部数据库联调 | `K_SPIDER_LIVE_DB='<连接串>' dotnet test k-spider-dotnet.sln -c Release --filter "TestCategory=Live"` |
| crawler 离线测试 | `dotnet test tests/k-spider-crawler-tests/k-spider-crawler-tests.csproj --filter "TestCategory!=Live"` |
| crawler 目录与抓取 PostgreSQL 联调 | `K_SPIDER_LIVE_DB='<连接串>' dotnet test tests/k-spider-crawler-tests/k-spider-crawler-tests.csproj --filter "TestCategory=Live"` |
| 初始化业务表 | `psql -X -v ON_ERROR_STOP=1 -1 -d k_spider -f db/001_business_tables.sql` |
| 初始化系统设施表 | `psql -X -v ON_ERROR_STOP=1 -1 -d k_spider -f db/002_sys_tables.sql` |
| 初始化认证表（预留，用户系统待定） | `psql -X -v ON_ERROR_STOP=1 -1 -d k_spider -f db/003_auth_tables.sql` |

## 端口

| 用途 | 端口 | 定义位置 | 变更时还必须同步 |
| --- | --- | --- | --- |
| admin REST（开发） | `5094` | [appsettings.json](../../src/k-spider-admin/appsettings.json) 的 `Admin:Endpoints:RestPort` | [vite.config.ts](../../web/vite.config.ts) 的 `/api` 代理 |
| admin gRPC（开发） | `5095` | [appsettings.json](../../src/k-spider-admin/appsettings.json) 的 `Admin:Endpoints:GrpcPort` | 节点连接配置与部署端口 |
| web 开发服务器 | `5173` | [vite.config.ts](../../web/vite.config.ts) | 文档中的端口说明 |
| 前端 E2E preview | `5899` | [playwright.config.ts](../../web/playwright.config.ts) | `webServer` 与 `use.baseURL` |
| crawler | 无 HTTP 端口 | 同步目录后连接 admin gRPC 接单 | 不适用 |

端口数字的唯一来源是本表；其他文档只允许原样引用，不写第二种写法。漏同步的变化会出现
“服务起来了但前端连不上”或 E2E 超时。

前端 E2E 需要先构建 `web/dist`（`cd web && pnpm build`，或 `bash scripts/build-web.sh`）；
Playwright 用 preview 伺服构建产物。Live E2E 不启动 preview，要求 admin 已在 5094 运行并连接目标 PostgreSQL；
`LIVE_BASE_URL` 由环境注入（默认 5094）。用户系统暂缓期间 Live 用例匿名执行，无需凭据（ADR 0014）。

## 自包含发布与恢复演练

在通过全量校验的干净工作区运行。发布目录使用仓库外尚不存在的路径。运行时标识要匹配目标操作系统和架构，例如本机 Apple Silicon 用 `osx-arm64`，Linux x64 用 `linux-x64`。首次发布需要对应的 .NET 运行时包。

```bash
./scripts/publish.sh osx-arm64 "$HOME/k-spider-release-$(git rev-parse --short HEAD)"
```

脚本重新构建 web，按服务分目录发布 Release 可执行文件，附上当前 SQL 基线、恢复核对脚本、systemd 单元与版本切换脚本。完成构建后对平台标记和所有普通文件生成 SHA256SUMS 清单，校验成功才可部署。失败目录留作排查，禁止用作部署包。切换版本前保留上一份完整目录，检查目标机执行权限、服务工作目录、环境变量及本文「远程节点接入」。脚本不安装服务、不连接数据库。

在与包同平台的开发机上用普通用户执行下面的独立演练。需要本仓库的构建和浏览器测试环境、PostgreSQL 服务端和客户端工具在 PATH 中，运行者有权创建临时实例。演练范围见 [testing.md](testing.md)「发布演练」。

```bash
./scripts/rehearse-release.sh "$HOME/k-spider-release-$(git rev-parse --short HEAD)"
```

如需在上述演练末尾执行 [testing.md](testing.md)「四站小批量实测」，取得授权后将同一命令改为以下形式。只为本次临时采集进程设置四站的列表、详情域名。不修改本机配置，也不接入现有渠道。

```bash
./scripts/rehearse-release.sh "$HOME/k-spider-release-$(git rev-parse --short HEAD)" --news
```

备份演练在无并发写入的**隔离测试库**执行。用 PostgreSQL 客户端的 `PGHOST`、`PGPORT`、`PGUSER` 和独立凭据文件选择实例，显式指定 `PGDATABASE`。以下命令仅向新建的空库恢复可信备份，目标已存在时立即停止。备份含原始载荷和任务元数据，须限制访问并置于仓库外。

```bash
(
  set -euo pipefail
  umask 077
  : "${PGDATABASE:?请显式设置来源测试库}"
  archive=$(mktemp -d)
  echo "演练目录 $archive"
  target="k_spider_restore_$(date +%Y%m%d%H%M%S)"
  psql -X -qAt -v ON_ERROR_STOP=1 -f deploy/verify-restore.sql > "$archive/before"
  pg_dump -Fc -Z0 -f "$archive/backup.dump" "$PGDATABASE"
  createdb -T template0 "$target"
  pg_restore --exit-on-error --single-transaction --no-owner --no-privileges -d "$target" "$archive/backup.dump"
  psql -X -qAt -v ON_ERROR_STOP=1 -d "$target" -f deploy/verify-restore.sql > "$archive/after"
  diff -u "$archive/before" "$archive/after"
  echo "恢复核对完成 $target"
)
```

核对项目见 [verify-restore.sql](../../deploy/verify-restore.sql)。在停写且相同 PostgreSQL 主版本下比对所有业务及运行表的逐行摘要，核对序列和归属。输出含内部编号，应放入受限目录并在核对后回收。数据一致后在隔离副本核对必要表、列类型和唯一约束，禁用真实调度，检查管理端启动、采集节点注册、新增量心跳与重放。启动检查失败时先核对基线版本和还原日志，不切换流量。用隔离副本验证新写入，并检查在原恢复库增量复跑不会重复产出。此演练不包含角色、对象权限、证书或外部配置。不要让两个 admin 同时连接同一库。回滚应用前先核对旧版本与现有结构是否兼容，需要恢复数据时先停写、保留现场，再从新库核对，避免覆盖原库。演练完成后按环境要求回收临时库与备份。

### 指定主机的 SSH 演练

在本机准备与目标架构一致的可信发布包。示例中的 `test-linux` 为部署方已核验主机指纹的 SSH 别名。目标账号须为普通用户，具备可执行的临时目录、Bash、tar、curl、Python 3、pg_config 和 PostgreSQL 服务端及客户端工具。机器无需 SDK。可用 `K_SPIDER_SSH_CONFIG` 指定本机 SSH 配置文件，凭据不随包传递。

```bash
./scripts/publish.sh linux-arm64 "$HOME/k-spider-candidate"
./scripts/rehearse-ssh.sh test-linux "$HOME/k-spider-candidate" "$HOME/k-spider-previous"
```

第三个参数为可选的同平台旧包。省略时只验候选版。脚本校验清单，通过 SSH 将包、演练脚本与登记夹具送入独立目录，使用临时库和回环端口。退出时停止本轮服务并清理远端目录。首行给出本机诊断文件路径，保存时间、阶段、断言和异常类型。失败先对照最后阶段，保留脱敏记录后再清理该文件。无需上传服务日志、环境配置或数据库备份。结果范围见 [testing.md](testing.md)「指定 Linux 测试机」。

### 持续运行核对

- 按 [0037-workload-and-acceptance.md](../20-adr/0037-workload-and-acceptance.md) 升级，配置项见 [admin.md](../10-architecture/admin.md)「加工积压和节点上限」。满载时先看在途任务和心跳负载，等候释放后再试。换版后观察各类积压和最近成功时间，只有巡检时间刷新时检查故障隔离与行锁。
- 上线前由部署方指定处置人、可接受的数据丢失量与恢复时长，按此选择备份间隔、异地保管和恢复演练窗口。单独监测服务单元与管理端回环探活，在管理端自身停止时也能发现问题。
- 首次升级追新队列时遵循 [0031-discovery-queue.md](../20-adr/0031-discovery-queue.md) 的兼容顺序。停写并核对备份后应用包内 [001_business_tables.sql](../../db/001_business_tables.sql)，核对启动检查和待办数量，所有节点更新完成后再选用新方案。
- 引入采集故障恢复时按 [0032-crawl-recovery.md](../20-adr/0032-crawl-recovery.md) 的升级与回退顺序切换。用包内 [002_sys_tables.sql](../../db/002_sys_tables.sql) 更新系统基线，启动前核对管理端与各采集节点是否连接同一库和同一 schema。
- 按 [0033-crawl-continuity.md](../20-adr/0033-crawl-continuity.md) 切换管理端和采集节点。意外出现多个管理端时先停多余实例，核对同一渠道的非终态任务、创建时间和调度进度。遇到建单冲突先刷新任务列表。短任务已经结束时也要检查最近一次手动采集，避免重复触发。
- 切换 [0034-operational-continuity.md](../20-adr/0034-operational-continuity.md) 时停掉连接该库的旧采集、管理和加工实例，备份后按上文更新系统基线。核对旧库主机占用及等待期限保留、恢复编号唯一，作业进度不变。启动新管理端检查运行保障，再启动其余新实例。旧采集端会自动接管过期许可，核对结束前禁止混跑或回退。切回前还须处理冲突任务和在途重放，保留扩展列。
- 升级 [0036-request-and-recovery.md](../20-adr/0036-request-and-recovery.md) 前记录各来源文章量、未完成作业和可用空间。停旧服务并按上文备份，更新系统基线后核对启动检查。管理端和加工端须使用同版解析器。先用小批量检查旧文章转为待加工、原文不变、当前匹配数回升，再按积压调整批量。回退时同时切回管理端和加工端并保留新增列，重新核对旧版结果和告警。
- 运行保障出现失败计数异常时，按渠道和样例资源编号核对原有计数、任务记录与备份。停写后只校正有证据的异常字段，无法确认时保留隔离。核对待办起点未刷新、健康行仍有产出。文章待办不下降时检查结果表持锁事务，解除后核对下一周期补偿。
- 升级 [0035-queue-progress.md](../20-adr/0035-queue-progress.md) 时按本文「自包含发布与恢复演练」停写备份、更新基线。核对原重放游标与暂停作业仍在，旧作业推进时间可为空。若无法排空，先核对阻塞位置，避免反复重建同一区间。
- 重放游标停滞时，在运行保障点击「查看重放」，核对最后详情、推进时间与错误。检查数据库长事务和阻塞关系。排除阻塞后确认原编号继续推进，暂停作业按原编号恢复。比较恢复后的可执行等待起点与最近推进时间，老作业的总排队提示仍可能保留。采集或增量心跳不能替代此检查。
- 详情重试时间异常时，按告警中的渠道与资源编号核对原失败记录及来源等待期限。备份后由维护人员按可核实的期限校正该条时间，再复核异常计数和实际领取顺序。无法确认时保持隔离，禁止清空失败次数或改写排队起点。
- 采集遇到限制页时先核对来源访问条件和主机等待状态。确认页面类型后再处理历史可疑原文，禁止通过放宽选择器或域名限制强行采集。恢复暂停渠道后先查原任务及期限，退役渠道按 [distributed.md](../10-architecture/distributed.md)「重派与取消」核对。
- 在途任务冲突时，按告警中的全部编号逐一核实渠道、节点和代次，确认哪些执行已经停止后再取消多余任务。复核保留任务能否按原重试次数继续对账。不要手工轮换令牌或重复建单。
- 进程启动后先读运行保障，核对预期在线节点、加工心跳与当前文章，再对启用的渠道核对任务编号和最近新增。发现长期无新增时，查看列表发现量、写入模式、重复覆盖、待回填和节点能力。禁止仅为消除告警扩大允许域名。
- 有未保存链接或列表连续触顶时，先核对报告任务的扫描范围和列表保存上限，再按站点访问条件调整采集间隔。最早待办时间长期不变时，优先检查能力等待、失败退避与详情吞吐。口径见 [admin.md](../10-architecture/admin.md)「持续运行接口」。
- 详情积压告警按 [admin.md](../10-architecture/admin.md)「持续运行接口」设置。调整环境变量 `K_SPIDER__Admin__Monitoring__DetailBacklogHours` 后重启管理端。按最早待办排查受阻原因，恢复后核对待办起点推进或清空。
- 列表中断时先对比最近任务与产出报告编号。编号不同时，按最近任务状态和错误排查本次失败，保留上次报告作对照。编号一致时核对本次已完成页数。读取失败查响应状态和等待期限，解析失败查规则与已登记响应。写入已回滚时按失败页核对数据库约束。写入结果待核对或报告缺失时，先确认数据库可用，再比对任务进度、已保存的资源键和写入数量。禁止按猜测的页码补写或清空已有资源。
- 遇到来源限流或验证页，按主机核对冷却到期时间、最早待办与其他主机的新增详情。等待到期后检查原待办是否补齐，不切换节点反复试采。发现详情写入受阻时按渠道和资源编号排查约束，修复后在运行保障确认恢复暂停项，再核对后续采集的详情与待办。若提示冲突，刷新后重新核对输入。
- 运行保障出现「释放待核对」时，按主机查原节点日志、响应等待要求和数据库异常。确认原请求已结束、存储可写且等待时间已过，才在「核对主机」中再次确认解除。无法查明时保持暂停，联系来源方核实。出现冲突先刷新，禁止复用旧编号或直接清表。核对后观察下一轮结果，确认其他主机仍有产出。
- 增量隔离与重放暂停分别处理。根据详情编号、输入时间和服务日志排查写入限制，消除原因后确认恢复，核对新文章与待办变化。恢复冲突时刷新状态。异常任务先按编号核实渠道、代次和执行节点，仅在确认无法继续时取消，再检查渠道互斥释放和下一轮产出。
- 回滚前记录阻塞项，核对 [0029-continuity.md](../20-adr/0029-continuity.md) 的兼容边界。出现恢复内容差异时保留受限证据并暂停写入，先核对备份时间点和库版本。

### Linux 托管与版本回滚

使用 [deploy/README.md](../../deploy/README.md) 中的模板。以下示例由部署管理员在单机执行。准备无登录权限的 `k-spider` 用户和同名组，安装根目录与发布目录归 root，服务只需读取和执行权限。把可信的 Linux 产物按版本放到 `/opt/k-spider/releases/`，保留上一个完整版本和环境配置。每台机器只启用相应角色，整个部署仅运行一个 admin。

在 `/etc/k-spider/` 按角色准备 `admin.env`、`crawler.env`、`process.env`，root 持有且权限 0600。每行写一个 `键=值`，不加 export。三者的 `K_SPIDER__Database__ConnectionString` 必须指向同一目标库。远程节点另见本文「远程节点接入」。证书放在服务可读的受控路径。按 [admin.md](../10-architecture/admin.md)「配置」核对加工超时和巡检频率。

[switch-release.sh](../../scripts/switch-release.sh) 在移动指针前检查本机平台、三个服务的可执行入口与运行文件、网页首页、数据库基线、单元、切换与恢复工具。拒绝开发配置和包内符号链接。安装、重复切换和回滚均重新计算全部普通文件的清单，拒绝增删或内容变化，失败保留原指针。使用 Linux 的 sha256sum 或 macOS 的 shasum。清单用于发现传输差错，部署方仍须独立确认包来源并使用可信切换脚本。无清单的历史版本需从可信原始构建重新制包，禁止从待核对目录补签。

升级前暂停管理写入并排空重放，包括排障后恢复暂停的作业。已有服务先执行下方停机命令，首次安装跳过停机。备份并按 [getting-started.md](getting-started.md)「初始化数据库」顺序应用目标版本的业务和系统基线。以下操作串行执行，遇错停止。

```bash
set -e
root=/opt/k-spider
version=release-001
units=(k-spider-admin.service k-spider-crawler.service k-spider-process.service)
# 已有部署停机时执行
systemctl stop "${units[@]}"
# 完成备份与基线升级后切换
"$root/releases/$version/switch-release.sh" "$root" "$version"
install -m 0644 "$root"/current/systemd/*.service /etc/systemd/system/
systemctl daemon-reload
systemctl enable --now "${units[@]}"
systemctl is-active "${units[@]}"
journalctl -u 'k-spider-*' --since '10 minutes ago' --no-pager
```

检查本机 `GET /api/health`、节点注册、周期心跳、作业及告警。启动失败时先看对应单元日志。异常退出由 systemd 重启，排除反复启动的故障后用 `systemctl reset-failed` 和 `systemctl restart` 指定对应单元。日志保留由目标机 journald 控制，勿在日志中输出环境文件。

切回上版时先按相同顺序停写、停机、保存现场。核对 `readlink /opt/k-spider/previous` 和数据库兼容性。使用 `/opt/k-spider/current/switch-release.sh /opt/k-spider --rollback`，还原对应配置，重新安装切回版本的单元并从 daemon-reload 起复做检查。脚本只替换目录链接，成功后 previous 指向切换前的版本，重复回滚会再次切换。切换前须确认上一版也具备清单和单元。数据库不兼容时按上节另库恢复并改连接，禁止直接覆盖原库。

## 脚本行为

- `scripts/verify.sh`：依次跑文档引用 / 重复 / 结构 / 状态四检查、技能清单、离线切换回归、前端校验
  （lint / format / 单元 / build / 体积 / 注释一致性）、E2E、后端构建（XML 注释一致性）、格式校验、v2 解决方案测试与 v1 过渡测试
  （排除 `TestCategory=Live`），最后核对 [legacy-tests.md](legacy-tests.md) 中的逐例清单。默认要求 dotnet / Node / pnpm / Playwright 浏览器齐全；
  仅本地冒烟可用 `--skip-tests` 跳过前端单元 / E2E 与后端测试，输出会显式标注。
- `scripts/build-web.sh`：`pnpm install --frozen-lockfile`（安装失败立即停止，显式更新锁文件后重试）→ `pnpm build` →
  清空 `src/k-spider-admin/wwwroot` 并复制 `web/dist`。
- `scripts/dev.sh`：前台同时启动 admin（REST 5094 / gRPC 5095）与 web（5173），Ctrl+C 停止全部子进程。
- `scripts/stop.sh`：按端口停止 5094 / 5095 / 5173 / 5899，停后复查；未释放时非零退出。
- `scripts/check-doc-references.mjs`：检查链接、行内路径、链接文字、章节引用、目录链接、裸文件名与措辞。
- `scripts/check-doc-duplication.mjs`：检查跨文件/同文件的精确重复正文行。
- `scripts/check-doc-structure.mjs`：检查状态块与日期、目录索引、ADR 必备章节、架构骨架、标题编号、
  代码块语言、待确认索引与过期路径。
- `scripts/check-doc-status.mjs`：从 [docs/README.md](../README.md)「文档状态」读取词表，校验状态取值、
  索引与正文一致、ADR 分组与规格验收结论。
- `scripts/check-skills-manifest.mjs`：检查 `.agents/dotnet-skills/manifest.json` 与 `.agents/skills/`
  的受管技能是否一致。

## 脚本选型

| 场景 | 用什么 | 现有例子 |
| --- | --- | --- |
| 流程编排：调用命令、串步骤、前置检查 | bash | [verify.sh](../../scripts/verify.sh)、[build-web.sh](../../scripts/build-web.sh)、[dev.sh](../../scripts/dev.sh)、[stop.sh](../../scripts/stop.sh) |
| 数据处理：文本 / JSON / 文件树 | Node `.mjs`，仅标准库、零依赖 | [check-doc-references.mjs](../../scripts/check-doc-references.mjs)、[sync-dotnet-skills.mjs](../../scripts/sync-dotnet-skills.mjs) |
| 机器守卫、契约与服务断言 | C# 测试，与 `dotnet test` 同跑 | 项目见 [testing.md](testing.md)「测试分层」 |

说明：Node 不是「前端专属」，它是构建期的既有依赖；`.mjs` 是 Node 的 ES Module 标准扩展名。
bash 只做编排，递归目录、正则提取、路径解析这类逻辑交给 `.mjs`，避免 BSD / GNU 差异与中文引号问题。

## 提交与推送

1. 按本文「常用命令」运行全量验证，推送时选联网验证并记录结果。
2. 确认没有残留的后台进程与临时文件；
3. 只有在项目所有者明确指示时才提交或推送；未经指示不提交、不推送、不改写远端历史。

提交信息使用 `type(scope): 说明` 格式，类型使用 `feat` / `fix` / `docs` / `refactor` / `test` / `chore`，
说明用中文写“为什么”；一次提交只做一件事，重构与功能拆开。
分支命名沿用 `feat/` / `fix/` / `docs/` / `chore/` 前缀。

## 后台进程收尾

`./scripts/dev.sh` 是前台运行，Ctrl+C 自带清理；以 `nohup ... &`、编辑器任务或 AI 一次性命令
后台启动的进程，交付前必须用 `./scripts/stop.sh` 收尾。脚本按端口定位 5094 / 5095 / 5173 / 5899，
停后复查；未释放时非零退出。排查单个端口也可手工执行：

```bash
lsof -nP -iTCP:5094 -sTCP:LISTEN
```

有输出说明仍有进程占用；确认是自己启动的进程后再结束，否则先排查是否连到了旧实例。

## 配置与凭据

- 配置优先级与凭据注入规则见 [AGENTS.md](../../AGENTS.md)；
- 仓库只保留配置键与默认值，不提交真实凭据；
- 新增配置键时，同步所属技术文档的「配置」章节和 [getting-started.md](getting-started.md) 的必要说明。

### 远程节点接入

按 [distributed.md](../10-architecture/distributed.md)「监听端点」配置。部署前确认节点能直接访问同一 PostgreSQL，系统信任 admin 的证书链，证书名称匹配连接地址。以下是环境变量映射示例，变量值从部署环境读取。不要把令牌、PFX 或密码加入仓库。

1. 在 admin 设置 `K_SPIDER__Admin__Endpoints__GrpcBindAddress` 为节点可达的接口 IP，`K_SPIDER__Admin__Grpc__CertificatePath` 为 PFX 绝对路径。需要时注入 `K_SPIDER__Admin__Grpc__CertificatePassword`。管理端保留回环，禁止用 `Kestrel:Endpoints` 增设监听。
2. 从密钥管理系统向 admin 的 `K_SPIDER__Admin__Grpc__NodeToken` 和 crawler 的 `K_SPIDER__Crawler__NodeToken` 注入同一个部署令牌。在 crawler 将 `K_SPIDER__Crawler__AdminAddress` 指向证书匹配的 HTTPS 节点地址和 gRPC 端口。
3. 重启服务，在本机控制台核对节点能力。轮换时同步更新两端并重新建立连接。回滚前先关闭对外监听，恢复两端本机配置。

## 数据访问与代理

- process 不使用 admin 的开发库默认值。按 [getting-started.md](getting-started.md)「加工已入库的文章」设置目标库并确认结果。

- 数据库连接串与调度参数由各服务配置提供；admin 的 `appsettings.json` 已包含数据库、
  端点与调度/对账配置键，业务配置随实现补齐；用户系统暂缓期间无用户认证配置键（ADR 0014）；
- admin 与 crawler 的开发库默认值分别在 admin 的 [appsettings.Development.json](../../src/k-spider-admin/appsettings.Development.json) 和 crawler 的 [appsettings.Development.json](../../src/k-spider-crawler/appsettings.Development.json) 中。两个文件只指定 PostgreSQL 主机、端口和库名，不随服务发布。
- 两个服务在 Development 环境共用本机 User Secrets。需要指定账号密码或更换开发库时，执行一次
  `dotnet user-secrets set "Database:ConnectionString" "<连接串>" --project src/k-spider-admin`
  即可覆盖两个服务的完整连接串。已配置 admin 的机器无需重复设置。显式设置的 `K_SPIDER__Database__ConnectionString` 优先；
- `dotnet run --project src/k-spider-crawler` 默认使用 `dev` 启动配置，设置 `DOTNET_ENVIRONMENT=Development`。
  非开发环境通过部署配置注入连接串，使用 `dotnet run` 时加 `--no-launch-profile` 避免套用本地启动配置；
- 前端开发期通过 Vite 代理访问 `/api`，生产同源部署不需要代理。

## 测试与门禁

- 测试分层与 Live 用例边界见 [testing.md](testing.md)；
- 文档四检查、技能清单、前端校验/E2E、后端构建/格式/测试都已接入 `verify.sh` 与 CI；
- CI 按 docs / backend / frontend 并行，质量口径与 verify 一致；决策见
  [0007-ci-parallel-jobs.md](../20-adr/0007-ci-parallel-jobs.md)。
- 交付前必须给出实际命令与输出，不得只写「已通过」。

## 环境排错

| 现象 | 处理 |
| --- | --- |
| `dotnet test` 输出 NU1900（NuGet 缓存目录权限） | 本机缓存权限问题，不影响测试；必要时清理 `~/.local/share/NuGet/http-cache` 后重试 |
| HTTPS 推送 `.github/workflows/` 被拒绝 | 当前 `origin` 已改为 SSH；若改回 HTTPS，PAT 需 `workflow` scope，见 [issue-tracker.md](../00-overview/issue-tracker.md) O |
| 端口被占用 | 先跑 `./scripts/stop.sh`；仍占用时按本文「后台进程收尾」检查旧实例 |
| Playwright 浏览器缺失 | 按本文「常用命令」安装 Playwright 浏览器 |
| 前端构建失败 | 按本文「脚本行为」重跑 `build-web.sh`，仍失败按报错定位依赖或类型 |
| 数据库连接失败 | 见 [getting-started.md](getting-started.md)「初始化数据库」 |
| `dotnet format` 校验失败 | 按本文「常用命令」的后端格式修复命令处理 |

## 待确认事项

- 目标主机的日志留存时长、备份位置和跨机恢复演练窗口。

## 相关文档

- [getting-started.md](getting-started.md)：首次环境准备与数据库初始化；
- [testing.md](testing.md)：测试分层、夹具与门禁；
- [add-a-feature.md](add-a-feature.md)：一次改动的完整步骤；
- [CONTRIBUTING.md](../../CONTRIBUTING.md)：提交前检查清单。
