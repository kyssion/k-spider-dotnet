# 问题追踪

> 状态：持续更新
> 最后更新：2026-12-15

已发现但尚未处理的问题，以及**可复现步骤、当前影响、处理方向**。

存在的意义：让「我知道这里有问题」不再只存在于某次对话里。条目被修复后**不删除**，
改为在「结论」列写明结果 —— 记录「曾经错在哪、怎么定的」比只留一份待办更有价值。

> 开放中只列可定位的问题；尚未落地的模块能力见本文「能力缺口」，其进度以
> 根 [README.md](../../README.md) 状态表和 [roadmap.md](roadmap.md) 为准。

## 开放中

| # | 问题 | 影响 | 复现/证据 | 处理方向 |
| --- | --- | --- | --- | --- |
| 1 | v1 测试仍是 crawler/process 的主要服务门禁 | v2 已有架构/契约守卫、gRPC 契约测试与 admin 核心测试，但 crawler/process 服务逻辑仍无测试；v1 与 v2 代码脱节 | `src/k-spider-test/` 引用归档项目；`tests/k-spider-guards/` 覆盖布局与契约，`tests/k-spider-grpc-tests/` 覆盖消息 round-trip，`tests/k-spider-admin-tests/` 覆盖 admin 状态机/调度/对账/认证图；见 [testing.md](../30-guides/testing.md)「测试分层」 | crawler/process 服务测试随 M3/M4 落地后替换，v1 测试不长期双轨 |
| 6 | 待确认事项分散在架构文档与指南 | 实现前需要逐项确认，指南类没有统一入口 | 契约 / 架构类见 [20-adr/README.md](../20-adr/README.md)「待确认」；指南类见 [30-guides/README.md](../30-guides/README.md)「指南待确认索引」 | 实现前先关闭对应模块的契约 / 架构项；指南项按索引逐项跟进 |
| 7 | `src/k-spider-dotnet-old/` 归档仍在仓库 | 全仓检索、依赖扫描与新手阅读会命中历史代码 | 根 [README.md](../../README.md) 项目结构 | 新测试替换 v1 后评估移出仓库或保持只读归档 |

## 能力缺口（按 roadmap 推进）

> 这些是模块状态 / 能力缺口，不是可复现缺陷；进度以 [roadmap.md](roadmap.md) 为准。

| # | 缺口 | 影响 | 方向 |
| --- | --- | --- | --- |
| 3 | crawler / web 只有骨架，process 未开始；admin 已落地核心 | 无法端到端跑通「抓取 → 处理 → 展示」 | 按 [roadmap.md](roadmap.md) 的 M2–M5 推进 |
| 5 | crawler 侧节点执行、process 与 web 首期页面未实现 | admin 侧认证/调度/对账已有实现与核心测试，但端到端契约仍未闭环 | 按 [roadmap.md](roadmap.md) 的 M3–M5 推进，补真实 DB / 节点联调测试 |

## 已处理

| # | 问题 | 结论 |
| --- | --- | --- |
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
| P | `src/k-spider-grpc/` 尚未创建 | 已创建 `src/k-spider-grpc/`（proto 草案 + 生成代码）与 `tests/k-spider-grpc-tests/`；admin / crawler 已引用；字段确认仍待 M2 |
| Q | CPM 中声明了未引用的 `Npgsql` 版本 | 已确认 admin 数据访问选型：linq2db 6.5.1 + Npgsql 9.0.3（[0011-admin-data-access-linq2db.md](../20-adr/0011-admin-data-access-linq2db.md)）；admin 已补引用，`Npgsql` 不再悬空 |
| R | 前端构建产物尚未接入 admin 托管 | admin 已实现 `wwwroot` 静态托管、静态资源缓存与 SPA fallback；`build-web.sh` 继续复制产物。同源页面 E2E 仍随 M5 页面落地补齐 |
| S | 重派/放弃 SQL 状态集合缺 `running`，死节点上的 running 任务永远无法重派或放弃，渠道互斥被永久占住 | 状态机与 [distributed.md](../10-architecture/distributed.md)「重派与取消」允许探测判死后 running → pushing / abandoned，但 `PostgresTaskRepository` 两处条件更新的 WHERE 只覆盖 pushing / push_failed / run_failed / pushed；Fake 仓储不检查状态导致单元测试掩盖漂移。已把 SQL 状态集合改为从 `AdminTaskStatus` 枚举派生（与状态机同源），Fake 镜像条件更新与 extra 合并语义；补 4 条离线回归用例（先红后绿）与 2 条 running 重派/放弃 Live 用例；Live 已于 2026-12-15 在开发库（真实 PostgreSQL）执行通过 2/2 |
| 8 | 页面级 302 未实现：未登录访问受保护页面返回 SPA shell 而非服务端重定向 | 所有者决策用户系统暂缓、移除全部用户控制（[0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md)）；页面 302 差异随认证移除消解，控制台匿名可访问，规格 0001 取消。未来用户系统回归时按 [auth.md](../10-architecture/auth.md)「未登录行为」契约实现页面拦截 |
| 9 | 渠道管理页面与规格 0003 存在验收缺口（暂停无二次确认、无分类树/分类筛选、缺 schedule 摘要） | 已补齐：列表与详情暂停均需二次确认（确认前不发请求）、分类树 + 分类筛选写入 URL、schedule 摘要列；离线 E2E 与组件测试覆盖新交互。规格 0003 于 2026-12-14 按所有者指令以当前实现正式确认，转为已实现；「暂停不隐式取消在跑任务」与 409/404 错误码一并确认 |

## 如何新增条目

1. 先在对应权威文档中确认行为是否符合既有约定 —— 有些「问题」其实是没读文档；
2. 填写可复现的证据（命令 + 输出，或最小复现步骤），不要只写「有问题」；
3. 修复后把条目从「开放中」移到「已处理」，在「结论」列写清最终怎么定的；涉及结构性决策时补 ADR 并在此引用编号。
