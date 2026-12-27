# 路线图

> 状态：持续更新
> 最后更新：2026-12-27

本机阶段记录见 [measurements.md](../30-guides/measurements.md)「按来源的存储与恢复」（M21.13）、「格隆汇补读预算」（M22.8）和「多客户端检索与日期预留」（M23.7）。
模块落地状态见根 [README.md](../../README.md)。本文按优先级安排工作，里程碑编号保留历史顺序。

## 近期优先级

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
