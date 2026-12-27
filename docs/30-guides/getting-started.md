# 首次跑通

> 状态：持续更新
> 最后更新：2026-12-27

从仓库根目录开始。只运行默认测试时，准备好 SDK、前端依赖和 Chromium 后即可运行 `./scripts/verify.sh`。联调服务再初始化数据库，实站采集另需访问授权。

## 环境要求

- .NET SDK 见 [global.json](../../global.json)。联调需 PostgreSQL 15+ 和命令行客户端。
- 前端可按 [ci.yml](../../.github/workflows/ci.yml) 选用 Node.js 22 最新补丁版（至少 22.12）和 pnpm 12。先安装锁定依赖，再安装测试浏览器。

```bash
pnpm --dir web install --frozen-lockfile
pnpm --dir web exec playwright install chromium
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

下面以本机 PostgreSQL 为例。确认建库、执行 DDL 和各服务连接的是同一实例。若使用远程库，在建库和初始化时也要指定相应主机、端口和用户。开发库默认值及本机凭据配置见 [dev-workflow.md](dev-workflow.md)「数据访问与代理」。

在 admin、crawler 和 process 各自的终端中先设置连接串，替换示例占位符，避免把真实凭据留在命令历史中。

```bash
export K_SPIDER__Database__ConnectionString='Host=localhost;Port=5432;Database=k_spider;Username=<user>;Password=<password>'
```

各用一个终端启动以下进程。加工服务见本文「加工已入库的文章」。

```bash
dotnet run --project src/k-spider-admin
dotnet run --project src/k-spider-crawler
pnpm --dir web dev
```

打开 Vite 输出的本地地址，检查「适配器」能否加载目录并显示在线节点。只同步目录的节点不能接单。端口与代理见 [dev-workflow.md](dev-workflow.md)「端口」。

## 采集国家统计局最新发布

以下操作会访问公开站点并保存数据。使用独立联调库，先按上文启动两个服务和控制台。非默认 gRPC 地址通过 crawler 终端的 `K_SPIDER__Crawler__AdminAddress` 指定。

1. 在「适配器」搜索“国家统计局”，核对列表和详情均有同一个在线节点支持。单独同步目录不会接单。
2. 在「渠道」新建分类“国家统计局”，选中该分类并新建“最新发布”。列表选择 `stats.zxfb.list`，详情选择 `stats.zxfb.detail`，点击“填入统计局预设”。将每轮批量上限设为 1，写入选“跳过重复”。确认表单显示有在线节点可执行。
3. 将渠道状态设为“启用”，保持定时调度关闭并保存。在渠道详情点击「立即采集」，从「任务」查看执行状态。
4. 在渠道详情点“浏览资源”，打开有详情的条目，从“阅读内容”选择对应发布稿。可逐段阅读 HTML 原文或下载完整文件。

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

在「新建渠道」填写名称和分类，点击所需预设（新浪财经滚动、每日经济新闻头条、证监会要闻、同花顺财经要闻），核对列表入口、详情域名、批量与节点提示。首次验证选择「单条试采」，启用渠道并手动采集。检查任务、原文和加工结果（见本文「加工已入库的文章」）后，编辑渠道并套用对应预设，选择「持续追新」，复核列表保存上限、每轮详情批量、写入模式及调整过的采集规则，再单独开启调度。两项预算的关系见 [crawler.md](../10-architecture/crawler.md)「渠道采集规则」。配置语义见 [web.md](../10-architecture/web.md)「试采与持续运行」，外站边界见 [testing.md](testing.md)「四站小批量实测」。日历模式按选定时区运行，示例 `0 9 * * 1-5` 表示周一至周五 9 点。

若任务提示「来源解析为代理映射地址」，先确认本机确实使用可信透明代理，限制见 [crawler.md](../10-architecture/crawler.md)「渠道采集规则」。仅当前终端可设置 `K_SPIDER__Crawler__AllowFakeIp=true`。若希望本机 Development 后续启动也生效，可执行 `dotnet user-secrets set "Crawler:AllowFakeIp" "true" --project src/k-spider-crawler`，随后重启 crawler。退出该代理环境后用 `dotnet user-secrets remove "Crawler:AllowFakeIp" --project src/k-spider-crawler` 移除本机设置并重启。无需修改渠道 URL。

## 加工已入库的文章

按 [dev-workflow.md](dev-workflow.md)「常用命令」启动持续加工。在「运行保障」检查心跳、待办和失败数，在「文章」搜索并核对正文和原文。重放前确认详情编号范围，已有结果会被覆盖。入队后保留作业筛选链接。遇到存储告警时核对故障详情和数据库日志，排除原因后在「运行保障」按编号找到暂停的重放，确认恢复位置。独立命令、周期行为及退出码见 [process.md](../10-architecture/process.md)。

```sql
SELECT detail_id, status, title, source_url, fail_count, next_retry_at
FROM processed_article ORDER BY detail_id DESC LIMIT 10;
```


联调结束后按 [dev-workflow.md](dev-workflow.md)「后台进程收尾」停止本次服务。
