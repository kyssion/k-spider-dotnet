# 0016 适配器代码注册、自动同步与节点能力展示

> 状态：已确认
> 最后更新：2026-12-16
> 决策人：项目所有者（要求登记和只读目录，并确认扩展节点注册消息且保持调度不变）
> 关联：[0008-grpc-contract-project.md](0008-grpc-contract-project.md)、[0015-channel-configuration-and-reading.md](0015-channel-configuration-and-reading.md)
> 影响：crawler 启动、适配器元数据、gRPC 注册、admin 查询与控制台

## 背景

渠道表单依赖适配器目录。手工插入无法保证编码能解析到实现，部署过程中不同节点可能运行不同版本。

## 备选项

| 选项 | 优点 | 代价 |
| --- | --- | --- |
| 代码注册、持久目录与在线能力分开（选择） | 保留历史，可反映多版本节点的实际声明 | 需要处理旧节点未上报 |
| 运营直接修改目录 | 录入简单 | 不能据此生成或验证实现 |
| 单节点启动时覆盖全库 | 操作简单 | 会抹去其他节点与历史版本的记录 |

## 决策

crawler 扫描代码并自动登记，复用仓库现有 linq2db 和 Npgsql。目录供只读查询与渠道绑定，在线能力按连接实时聚合。沿用 ADR 0008 共享生成库，采用向后兼容的注册消息扩展，保持选点与重派不变。增加独立的 crawler 测试项目。

## 后果

- 同步与回滚均保留历史条目。全量缺失仅在所有在线 crawler 明确报告后才能判断。节点离线不会删除配置，撤回新版本只需恢复旧程序，旧端会忽略新字段。
- 目录可在节点离线时使用。若要按能力派发任务，需重新评估并确认调度契约。
- 语义见 [data-model.md](../10-architecture/data-model.md)、[crawler.md](../10-architecture/crawler.md) 与 [distributed.md](../10-architecture/distributed.md)，页面见 [0006-adapter-catalog.md](../40-specs/0006-adapter-catalog.md)。
