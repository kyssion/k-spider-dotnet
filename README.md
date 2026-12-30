# k-spider

通用爬虫数据抓取和分析平台：**抓取 → 处理 → 展示**，一条数据链路——原始载荷原样入库，提取加工产出结构化数据，web 前端展示。定位、目标与非目标见 [vision.md](docs/00-overview/vision.md)。

| 职责 | 项目 | 状态 |
|---|---|---|
| 抓取（底层） | `k-spider-crawler` | 实现中 |
| 处理（中间层） | `k-spider-process` | 实现中 |
| 管理（旁路） | `k-spider-admin` | 实现中 |
| 展示（顶层） | `web/`（前端项目） | 实现中 |

模块状态按未开始、骨架、实现中、可用标记。控制台与管理 API 当前匿名开放，部署边界见 [SECURITY.md](SECURITY.md)。

## 常用入口

| 开发任务 | 从这里开始 |
| --- | --- |
| 第一次启动、联调与排错 | [getting-started.md](docs/30-guides/getting-started.md) → [dev-workflow.md](docs/30-guides/dev-workflow.md) |
| 了解当前来源与数据流 | [features.md](docs/00-overview/features.md) → [system-overview.md](docs/10-architecture/system-overview.md) |
| 选择下一项工作 | [roadmap.md](docs/00-overview/roadmap.md) → [issue-tracker.md](docs/00-overview/issue-tracker.md) |
| 扩展功能或修改契约 | [add-a-feature.md](docs/30-guides/add-a-feature.md) → [20-adr/README.md](docs/20-adr/README.md) |
| 验证与交付 | [testing.md](docs/30-guides/testing.md) → [CONTRIBUTING.md](CONTRIBUTING.md) |
| 查找文档、维护约定与技能 | [docs/README.md](docs/README.md) → [AGENTS.md](AGENTS.md) |

交付前在仓库根目录执行 `./scripts/verify.sh`，覆盖范围见 [testing.md](docs/30-guides/testing.md)「当前门禁与目标门禁」。

## 项目结构

```text
k-spider-dotnet/                     仓库根 = 解决方案根
├── k-spider-dotnet.sln
├── db/                             现行 DDL 基线（001 业务 / 002 系统 / 003 认证预留，均幂等）
├── deploy/                         systemd 服务模板与恢复核对脚本（v1 单元已归档）
├── docs/                           唯一权威知识源（overview / architecture / adr / guides / specs / ai）
├── scripts/
├── .agents/skills/                 Agent Skills 标准技能（跨 agent / 模型共享）
├── web/                            前端项目（Node/pnpm，由 admin 托管构建产物）
├── src/
│   ├── ArticleInputs.cs            加工和查询共用的输入版本判据
│   ├── InlineFlash.cs              快讯原始条目的身份与全文判据
│   ├── JsonArticle.cs              JSON 稿件身份与正文可见性校验
│   ├── DetailInputs.cs             采集和故障恢复共用的资源版本判据
│   ├── TransactionRecovery.cs      三个服务共用的事务回滚异常处理
│   ├── k-spider-crawler/           底层：原始数据抓取
│   ├── k-spider-process/           中间层：数据加工
│   ├── k-spider-admin/             旁路：中央调度、集群维护与前端托管
│   ├── k-spider-grpc/              分布式契约：调度流 v1 与生成代码（admin / crawler 引用）
│   ├── k-spider-test/              v1 测试与夹具（门禁过渡，待新测试替换）
│   └── k-spider-dotnet-old/        v1 代码/部署/旧库导出只读归档（生产不依赖）
└── tests/
    ├── k-spider-guards/            v2 架构/契约守卫（离线，已入解决方案与门禁）
    ├── k-spider-admin-tests/       admin 核心与接口测试
    ├── k-spider-crawler-tests/     适配器、节点执行与入库回归
    ├── k-spider-process-tests/     文章提取、增量与重放回归
    └── k-spider-grpc-tests/        gRPC 契约消息 round-trip
```

v1 测试在独立门禁引用归档项目，逐例对照与保留边界见 [legacy-tests.md](docs/30-guides/legacy-tests.md)。v2 仅复用已登记的响应夹具。
