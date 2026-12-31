# k-spider 架构

> 状态：持续更新
> 最后更新：2026-12-31

本文定义系统分层、模块边界与依赖方向；各机制的细节以对应主题文档为准。平台定位、模块状态与
主要契约见本文「相关文档」。

## 定位与职责

web 通过 admin 的 HTTP API 读写业务数据。admin 负责调度和运行监控，通过 gRPC 向 crawler 派发采集任务。process 独立运行，通过 PostgreSQL 接收采集结果和重放作业。各服务不直接依赖对方的内部实现。

## 结构与约定

### 模块

| 层 | 模块 | 项目 | 职责 |
|---|---|---|---|
| 底层 | 抓取 | `k-spider-crawler` | 原始数据抓取入库；自含数据模型与存储访问 |
| 中间层 | 处理 | `k-spider-process` | 消费原始载荷，提取加工为结构化/格式化数据 |
| 旁路 | 管理 | `k-spider-admin` | 中央调度器：任务分发与对账、节点心跳与集群维护；托管 web 前端并承载后台 API |
| 顶层 | 展示 | `web/` | 前端页面（Node/pnpm，非 .NET）：展示与操作界面 |

### 机制索引

本节只做机制索引，模块状态以根 [README.md](../../README.md) 为准。

- **数据模型**：从适配器注册、渠道配置到原文和文章结果；语义见 [data-model.md](data-model.md)，物理结构见 [001_business_tables.sql](../../db/001_business_tables.sql)；
- **抓取**：crawler 的 hosting / channel / engine / adapter / parser / kernel / common / repository 分层，以及 HttpGateway、反爬验证、write_mode 入库、双键水位，见 [crawler.md](crawler.md)；
- **调度**：admin 中央调度 + 节点执行，gRPC 双向流、任务包、对账与取消，见 [distributed.md](distributed.md)；
- **admin 实现**：服务模块结构、REST 管理 API、前端托管与部署，见 [admin.md](admin.md)；
- **web 前端**：技术选型、目录结构、页面路由与交互约定，见 [web.md](web.md)；
- **认证与账号（用户系统待定）**：已按 [0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md) 移除；未来设计见 [auth.md](auth.md)；
- **功能与运维**：数据源清单、抓取/分析/控制台/运维能力见 [features.md](../00-overview/features.md)；
- **处理与分析**：首期加工见 [process.md](process.md)；目标语义层 / 查询引擎 / 物化按真实需求立项，不预建；v1 的只读分析页面不等同于目标分析引擎。

### 边界与不变量

本节引用各主题的唯一来源：

- 模块依赖方向与服务边界：见本文「模块」与各服务技术文档；
- 数据与执行状态、写入规则、水位与时间：见 [data-model.md](data-model.md)「数据与执行状态分离」「写入规则」「水位与时间」；
- 调度状态机、派发 token、对账与取消：见 [distributed.md](distributed.md)「状态机」「防竞态写入」「对账」「重派与取消」；
- 用户系统暂缓期间的匿名边界与安全依赖：见 [0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md) 与 [SECURITY.md](../../SECURITY.md)；未来认证设计见 [auth.md](auth.md)「结构与约定」「安全」；
- gRPC 契约项目与 v1 协议：见 [distributed.md](distributed.md)「gRPC 双向流」与 [0008-grpc-contract-project.md](../20-adr/0008-grpc-contract-project.md)；
- 各服务不共享实体项目：见本文「模块」与根 [README.md](../../README.md) 项目结构。

### 事务故障

三个服务通过链接源码编译 [TransactionRecovery.cs](../../src/TransactionRecovery.cs)。事务体失败后，整笔回滚独立于请求取消。只有回滚返回成功，才能继续按原异常处理业务冲突、取消或锁竞争。回滚也失败时，`RollbackFailureException` 在主异常链保留首因，另以 `RollbackError` 记录回滚故障。异常格式化只展示两侧的类型，各服务通过各自的 `KDbException` 报告存储失败。提交阶段故障不进入显式回滚分支。

保存点回滚已确认后，[DetailWrites.cs](../../src/k-spider-crawler/Repository/DetailWrites.cs) 归还资源并登记隔离，[ArticleRepository.cs](../../src/k-spider-process/ArticleRepository.cs) 登记增量拒写，[ArticleReplay.cs](../../src/k-spider-process/ArticleReplay.cs) 更新重放退避。三处通过 `RestoreAndRecordAsync` 分辨回滚失败与登记失败。后者遇到数据库异常或超时时，由 `FailureRecordingException` 保留触发恢复的首因和独立的 `RecordingError`，格式化同样只展示类型。取消、程序错误与未命中资源时重抛的原异常保持原分类。任一步失败均由外层尝试整笔回滚，未提交的隔离不计入结果。

## 核心流程

1. admin 读取 `channel.schedule` 规划渠道轮任务包，按节点负载派发给 crawler；
2. crawler 把列表资源写入 `data_source`，按预算领取当前或历史待办。普通文章下载详情，快讯从列表条目取得全文，两条路径都写入 `data_detail`。任务完成不保证积压清空或快讯无缺口；
3. process 按 [ArticleInputs.cs](../../src/ArticleInputs.cs) 匹配成功详情和解析器版本，增量加工或按范围重放，结果写入 `processed_article`。admin 查询时用相同判据识别当前结果；
4. web 通过 admin 的同源 REST API 检索文章、核对原文、发起采集与重放，入口见 [web.md](web.md)；
5. admin 周期对账非终态任务，处理节点失联、任务超时、重派与取消。

流程的详细状态机、重试与失败边界分别见 [distributed.md](distributed.md)、[crawler.md](crawler.md) 与 [process.md](process.md)。

## 数据与接口

- **服务间数据契约**：PostgreSQL 是 crawler 与 process 的主要契约面；业务表语义见 [data-model.md](data-model.md)，系统设施表见 [distributed.md](distributed.md)，认证表（预留）见 [auth.md](auth.md)；
- **admin REST API**：web 的唯一数据入口；用户系统暂缓期间匿名可访问（ADR 0014），端点清单与 DTO 见 [admin.md](admin.md)；
- **gRPC**：admin 与 crawler 节点之间的调度通道；协议与端口拆分见 [distributed.md](distributed.md)；
- **物理结构**：三份 DDL 是物理结构唯一权威；文档只维护语义与规则。

## 配置

系统级配置优先级与凭据注入规则以 [AGENTS.md](../../AGENTS.md) 为唯一来源；各服务的配置键、默认值与环境变量见对应技术文档的“配置”章节。平台架构层不引入独立配置项。

## 测试与守门

测试分层、当前与目标门禁、Live 用例与门禁边界见 [testing.md](../30-guides/testing.md)；crawler 的测试分层见
[crawler.md](crawler.md)。文档四检查与技能清单的环节见 [testing.md](../30-guides/testing.md)「测试分层」。

## 待确认事项

跨模块的待确认事项集中登记在 [20-adr/README.md](../20-adr/README.md)；各主题细节见对应文档的“待确认事项”章节。

## 相关文档

- [vision.md](../00-overview/vision.md)：平台定位、目标与非目标；
- [roadmap.md](../00-overview/roadmap.md)：里程碑与暂不考虑事项；
- [data-model.md](data-model.md)、[distributed.md](distributed.md)：现行契约面；[auth.md](auth.md)：未来认证设计（用户系统待定）；
- 根 [README.md](../../README.md)：模块落地状态与仓库结构。
