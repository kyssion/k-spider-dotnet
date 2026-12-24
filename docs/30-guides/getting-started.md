# 首次跑通

> 状态：持续更新
> 最后更新：2026-12-24
本文范围：环境准备、数据库初始化、启动与首次验证；日常命令见 [dev-workflow.md](dev-workflow.md)。

让新加入的人在最短时间内把仓库跑起来，并能判断「跑起来了」与「业务已实现」不是一回事。
平台定位见 [vision.md](../00-overview/vision.md)；模块状态以根 [README.md](../../README.md) 状态表为准。

## 环境要求

- .NET SDK：版本由 [global.json](../../global.json) 锁定，当前为 `10.0.100`，`rollForward` 为 `latestFeature`；
- PostgreSQL 15+；
- Node.js 20+ 与 pnpm（仅 web 前端）；
- Playwright 浏览器：完整 `./scripts/verify.sh` 需要；首次运行
  `pnpm --dir web exec playwright install chromium`。

## 前置产物

- 根目录的 `k-spider-dotnet.sln`；
- `db/` 下的三个幂等 DDL：`001_business_tables.sql`、`002_sys_tables.sql`、`003_auth_tables.sql`；
- `web/pnpm-lock.yaml`。

## 构建后端

```bash
dotnet build k-spider-dotnet.sln
```

## 初始化数据库

创建数据库后按顺序执行 DDL；三个脚本都是幂等的，可重复执行。数据库已存在时跳过 `createdb`：

```bash
createdb k_spider
psql -X -v ON_ERROR_STOP=1 -1 -d k_spider -f db/001_business_tables.sql -f db/002_sys_tables.sql -f db/003_auth_tables.sql
```

升级已有实例时先停写、备份，用同一条 psql 命令只指定最新的 001、002，事务报错立即停止升级。重放扩展的兼容与回退见 [0027-recovery-and-observability.md](../20-adr/0027-recovery-and-observability.md)。系统基线依赖业务渠道表，升级时从尚存的任务历史补入调度进度。已清除的记录无法补回。

物理结构以 DDL 为唯一权威；业务语义、系统设施表分别见
[data-model.md](../10-architecture/data-model.md)、[distributed.md](../10-architecture/distributed.md)；
003 认证表为预留基线（用户系统待定，见 [0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)），
未来设计见 [auth.md](../10-architecture/auth.md)。

## 启动服务

在独立终端分别运行 admin、crawler 和 web。两个服务的默认开发库与凭据配置见 [dev-workflow.md](dev-workflow.md)「数据访问与代理」。若用环境变量覆盖默认值，请在两个后端终端分别设置相同的完整连接串。

```bash
export K_SPIDER__DATABASE__CONNECTIONSTRING='Host=192.168.64.2;Port=5432;Database=k_spider;Username=<user>;Password=<password>'
dotnet run --project src/k-spider-admin
dotnet run --project src/k-spider-crawler
cd web && pnpm install && pnpm dev
```

开发期 admin REST 监听 `http://localhost:5094`、gRPC 监听 `http://localhost:5095`
（见 [appsettings.json](../../src/k-spider-admin/appsettings.json) 的 `Admin:Endpoints`）；web 开发服务器监听
`http://localhost:5173`，`/api` 代理到 5094（见 [vite.config.ts](../../web/vite.config.ts)）。
crawler 不监听 HTTP，启动时自动同步已编入的适配器。空清单不会写库，查看清单和单次登记见 [dev-workflow.md](dev-workflow.md)「常用命令」。

## 采集国家统计局最新发布

以下操作会访问公开站点并保存数据。使用独立联调库，先按上文启动两个服务和控制台。非默认 gRPC 地址通过 crawler 终端的 `K_SPIDER__Crawler__AdminAddress` 指定。

1. 在「适配器」搜索“国家统计局”，核对列表和详情均有同一个在线节点支持。单独同步目录不会接单。
2. 在「渠道」新建分类“国家统计局”，选中该分类并新建“最新发布”。列表选择 `stats.zxfb.list`，详情选择 `stats.zxfb.detail`，点击“填入统计局预设”。将每轮批量上限设为 1，写入选“跳过重复”。确认表单显示有在线节点可执行。
3. 将渠道状态设为“启用”，勾选“启用定时调度”，间隔填 3600 秒并保存。等待调度，或在渠道详情点击「立即采集」，从「任务」查看执行状态。
4. 在渠道详情点“浏览资源”，打开有详情的条目，从“阅读内容”选择对应发布稿。可逐段阅读 HTML 原文或下载完整文件。验证结束后如需停止后续采集，在「渠道」暂停。

范围和已验证边界见 [0007-stats-channel.md](../40-specs/0007-stats-channel.md)。

## 使用通用采集规则

按 [crawler.md](../10-architecture/crawler.md)「渠道采集规则」配置 crawler 的允许域名并重启节点。示例中保留统计局，并允许四条预设的列表和详情。只添加实际需要的域名。

```bash
export K_SPIDER__Crawler__AllowedHosts__0=www.stats.gov.cn
export K_SPIDER__Crawler__AllowedHosts__1=feed.mix.sina.com.cn
export K_SPIDER__Crawler__AllowedHosts__2=finance.sina.com.cn
export K_SPIDER__Crawler__AllowedHosts__3=www.nbd.com.cn
export K_SPIDER__Crawler__AllowedHosts__4=www.csrc.gov.cn
export K_SPIDER__Crawler__AllowedHosts__5=news.10jqka.com.cn
```

在「新建渠道」填写名称和分类，点击所需预设（新浪财经滚动、每日经济新闻头条、证监会要闻、同花顺财经要闻），核对列表入口、详情域名、批量与节点提示。首次验证选择「单条试采」，启用渠道并手动采集。检查任务、原文和文章后，编辑渠道并套用对应预设，选择「持续追新」，复核列表保存上限、每轮详情批量、写入模式及调整过的采集规则，再单独开启调度。两项预算的关系见 [crawler.md](../10-architecture/crawler.md)「渠道采集规则」。配置语义见 [web.md](../10-architecture/web.md)「试采与持续运行」，外站边界见 [testing.md](testing.md)「四站小批量实测」。日历模式按选定时区运行，示例 `0 9 * * 1-5` 表示周一至周五 9 点。

若任务提示「来源解析为代理映射地址」，先确认本机确实使用可信透明代理，限制见 [crawler.md](../10-architecture/crawler.md)「渠道采集规则」。仅当前终端可设置 `K_SPIDER__Crawler__AllowFakeIp=true`。若希望本机 Development 后续启动也生效，可执行 `dotnet user-secrets set "Crawler:AllowFakeIp" "true" --project src/k-spider-crawler`，随后重启 crawler。退出该代理环境后用 `dotnet user-secrets remove "Crawler:AllowFakeIp" --project src/k-spider-crawler` 移除本机设置并重启。无需修改渠道 URL。

## 加工已入库的文章

为 process 单独注入 `K_SPIDER__Database__ConnectionString`，指向与 admin 相同的数据库。按 [dev-workflow.md](dev-workflow.md)「常用命令」启动持续加工。在「运行保障」检查心跳、待办和失败数，在「文章」搜索并核对正文和原文。重放前确认详情编号范围，已有结果会被覆盖。入队后保留作业筛选链接。遇到存储告警时核对故障详情和数据库日志，排除原因后在「运行保障」按编号找到暂停的重放，确认恢复位置。独立命令、周期行为及退出码见 [process.md](../10-architecture/process.md)。

```sql
SELECT detail_id, status, title, source_url, fail_count, next_retry_at
FROM processed_article ORDER BY detail_id DESC LIMIT 10;
```

## 首次验证

```bash
./scripts/verify.sh
```

验证范围见 [testing.md](testing.md)「当前门禁与目标门禁」。真实采集需要单独验证，归档测试的保留原因见 [issue-tracker.md](../00-overview/issue-tracker.md) #1。

## 配置与凭据

配置优先级与凭据注入规则见 [AGENTS.md](../../AGENTS.md)。数据库连接串由部署方注入，仓库不提交真实凭据。

## 数据契约

- 服务间数据契约以 [data-model.md](../10-architecture/data-model.md) 与
  [distributed.md](../10-architecture/distributed.md) 为准；
- web 的数据入口以 [web.md](../10-architecture/web.md)「数据与接口」为准；
- 首次初始化只执行 DDL，不导入业务数据；003 含默认账号种子，属预留基线，现行代码不使用（用户系统待定，ADR 0014）。

## 待确认事项

- 生产网络与反向代理拓扑仍待确定，节点接入步骤见 [dev-workflow.md](dev-workflow.md)「远程节点接入」。

## 相关文档

- [dev-workflow.md](dev-workflow.md)：日常命令、端口、脚本行为与进程收尾；
- [testing.md](testing.md)：测试分层、夹具与门禁边界；
- [system-overview.md](../10-architecture/system-overview.md)：模块边界与依赖方向；
- [CONTRIBUTING.md](../../CONTRIBUTING.md)：贡献流程与提交前检查。
