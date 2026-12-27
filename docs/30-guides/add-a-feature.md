# 新增一个特性

> 状态：持续更新
> 最后更新：2026-12-27

先按 [change-protocol.md](../50-ai/change-protocol.md) 确定变更类别和确认顺序。用户可见行为从 [40-specs/README.md](../40-specs/README.md) 的验收标准开始。涉及契约变更时先查 [20-adr/README.md](../20-adr/README.md)「待确认」。

## 新增文章或快讯来源

1. 对照 [features.md](../00-overview/features.md)「数据源清单」选择相近来源。先判断通用列表规则与详情适配器是否够用。登记真实响应和抓取时间，夹具要求见 [testing.md](testing.md)「夹具」。
2. 按 [crawler.md](../10-architecture/crawler.md) 核对适配器注册、域名许可、资源键和详情回填。新增专用适配器时检查 [AdapterRegistry.cs](../../src/k-spider-crawler/Adapter/AdapterRegistry.cs)。测试重复发现、失败重试和中断恢复。快讯还要核对翻页重叠和缺口。
3. 若要产出文章，同时核对 [ArticleParser.cs](../../src/k-spider-process/ArticleParser.cs) 和 [ArticleInputs.cs](../../src/ArticleInputs.cs)。用同一篇原文验证解析、增量跳过、版本变化后重放和 admin 可读统计，见 [process.md](../10-architecture/process.md)。
4. 如提供渠道预设，检查 [news-presets.json](../../web/src/features/channels/news-presets.json) 和表单测试。验证试采配置、在线节点提示以及从文章返回原文的路径。更新来源清单，验收结论区分夹具回归和获授权的实站结果。

## 其他改动落点

| 改动 | 先核对 | 回归重点 |
| --- | --- | --- |
| 调度与 gRPC | [distributed.md](../10-architecture/distributed.md) 与 [scheduler.proto](../../src/k-spider-grpc/Protos/scheduler.proto) | 消息往返、旧节点兼容、取消重派与迟到回报 |
| 数据模型 | 业务语义见 [data-model.md](../10-architecture/data-model.md)，设施表见 [distributed.md](../10-architecture/distributed.md) | 对应基线重复执行、旧数据升级、事务失败与一致性 |
| admin API | [admin.md](../10-architecture/admin.md) 的端点、DTO 和错误语义 | 成功与拒绝路径、状态码、错误码、前端调用同步 |
| web 页面 | [web.md](../10-architecture/web.md) 的路由与状态约定 | 在 `web/src/api/` 接入请求，覆盖主路径、加载、空态、失败和重试 |

账号体系按 [0014-remove-user-system-for-now.md](../20-adr/0014-remove-user-system-for-now.md) 暂缓。普通页面与端点无需引入登录流程。

## 交付

按 [testing.md](testing.md) 选择回归范围，执行 [definition-of-done.md](../50-ai/definition-of-done.md) 的交付检查。将验收结果写回对应规格，未覆盖的外部环境单独说明。

## 待确认事项

- 规格模板与验收结论的细化程度；
- 新服务测试项目落地后，本文是否需要增加「测试项目接入」步骤；
