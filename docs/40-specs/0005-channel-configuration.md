# 0005. 分类与渠道配置维护

> 状态：已实现
> 最后更新：2026-12-16
> 关联 ADR：[0015-channel-configuration-and-reading.md](../20-adr/0015-channel-configuration-and-reading.md)

## 目标

从空分类树建立可调度的渠道，在控制台维护归属、参数与存储策略，保留已有采集记录。

## 非目标

不在线开发或注册适配器，不改变调度语义、传播分类状态或修改历史业务行。

## 用户场景

运营人员新建站点和栏目，绑定目录中已有的适配器。调整分类归属时子树一起移动，停用旧渠道时保留历史。

## 契约

端点、输入、错误和删除规则见 [admin.md](../10-architecture/admin.md)「配置维护」。沿用 [0003-channel-management.md](0003-channel-management.md) 的列表、详情与启停交互。

## 验收标准

- [x] 可新增根和子分类，编辑父级、名称、排序、状态；服务端拒绝循环、重名路径与删除非空分类。
- [x] 渠道表单支持选择分类和适配器、设置写入模式、保留期、固定间隔及扩展 JSON，错误时保留输入。
- [x] 删除与退役需明确确认；存在关联数据或任务时拒绝删除，退役渠道不能被编辑或恢复。
- [x] 保存后更新列表与详情，渠道可进入相应原始资源列表。

## 边界与异常

空适配器目录提供说明；不发送无效配置，重复提交锁定，冲突时刷新相关查询。已有未登记编码仅可原样保留。

## 验收结论

2026-12-16 完成配置端点与页面。见 [ConfigurationEndpoints.cs](../../src/k-spider-admin/Api/Endpoints/ConfigurationEndpoints.cs) 与 [ConfigurationDialog.tsx](../../web/src/features/channels/ConfigurationDialog.tsx)。

- [ConfigurationApiTests.cs](../../tests/k-spider-admin-tests/ConfigurationApiTests.cs) 通过进程内 HTTP 宿主覆盖增删改查与冲突。
- [ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 和 [configuration-reading.spec.ts](../../web/tests/configuration-reading.spec.ts) 覆盖表单、目录空态、退役确认与提交失败重试。
- 新建渠道默认暂停且关闭定时调度。实际数据库锁与外键行为需在配置 Live 库后运行 [PostgresRepositoryLiveTests.cs](../../tests/k-spider-admin-tests/Live/PostgresRepositoryLiveTests.cs)。
