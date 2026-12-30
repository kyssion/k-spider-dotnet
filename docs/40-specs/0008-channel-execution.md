# 0008. 渠道采集规则配置

> 状态：已实现
> 最后更新：2026-12-16
> 关联 ADR：[0018-channel-execution.md](../20-adr/0018-channel-execution.md)

## 目标

运营人员在渠道中配置拉取入口与解析方式，确认有节点可执行，按渠道限制抓取规模。

## 非目标

不执行用户脚本，不采集登录态内容，不在原始数据表存储提取后的业务字段。

## 用户场景

运营人员从统计局预设开始，也可组合 JSON 列表与 HTML 详情。编辑时能看到当前配置，保留与采集无关的扩展参数。

## 契约

字段见 [crawler.md](../10-architecture/crawler.md)，派发见 [distributed.md](../10-architecture/distributed.md)，保存与查询见 [admin.md](../10-architecture/admin.md)。

## 验收标准

- [x] 表单可配置入口、条目、链接、详情检查、翻页及请求限制，可读回和修改。
- [x] 不合法规则不能保存，无匹配能力时不派发。编辑渠道不改变已派任务及重派执行参数。
- [x] HTML 与 JSON 可以组合，按页和批量执行，原始条目及完整详情可读。
- [x] 既有统计局渠道和无快照任务继续可用，单篇失败和中断恢复保留原有语义。

## 边界与异常

拒绝越域链接、未知配置键和越界数值。规则不可用时不得回退为不受限访问。

## 验收结论

2026-12-16，在隔离 PostgreSQL 上运行 admin 与 crawler。经配置 API 建立统计局预设渠道，[SchedulerLoop.cs](../../src/k-spider-admin/Scheduler/SchedulerLoop.cs) 派发批量为 1 的任务，[RoundEngine.cs](../../src/k-spider-crawler/Engine/RoundEngine.cs) 完成一次实站采集。资源和详情查询接口各返回一条记录。随后通过浏览器新建通用 HTML 渠道，指定相同栏目和解析规则。[Reader.tsx](../../web/src/features/raw-data/Reader.tsx) 展示原文，下载文件与数据库详情均为 375483 字节，正文选择器对应的元素存在。另一个请求未授权域名的渠道没有建单。本机使用透明 DNS 映射，复现步骤见 [getting-started.md](../30-guides/getting-started.md)。

- [configuration-reading.spec.ts](../../web/tests/configuration-reading.spec.ts) 与 [ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 验证表单、能力预览及扩展参数保留。
- [ExecutionContractTests.cs](../../tests/k-spider-grpc-tests/ExecutionContractTests.cs)、[NodeSelectorTests.cs](../../tests/k-spider-admin-tests/NodeSelectorTests.cs) 和 [ReconciliationServiceTests.cs](../../tests/k-spider-admin-tests/ReconciliationServiceTests.cs) 验证校验、选点和重派。
- [RuleTests.cs](../../tests/k-spider-crawler-tests/RuleTests.cs) 和 [ResourceSnapshotLiveTests.cs](../../tests/k-spider-crawler-tests/ResourceSnapshotLiveTests.cs) 使用真实响应夹具核对统计局预设、两页 JSON 列表、HTML 详情、JSON 路径检查及历史资源恢复。新浪与华尔街见闻仅使用已登记的夹具。
