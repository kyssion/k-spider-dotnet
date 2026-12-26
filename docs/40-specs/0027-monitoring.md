# 结构化告警和运行趋势

> 状态：已实现
> 最后更新：2026-12-25
> 关联 ADR：[0040-monitor-samples.md](../20-adr/0040-monitor-samples.md)

## 目标

值守人员可以按紧急程度定位告警对象，结合采集负载和历史样本核对瓶颈。

## 非目标

不改变调度、阈值和日志去重，不新增外部告警通道或图表依赖。

## 用户场景

发现待办增多后，核对最近一周积压时段与在线节点数，回到当前节点查看在跑数，再按任务或资源编号定位原因。

## 契约

见 [admin.md](../10-architecture/admin.md)「运行诊断」及 [web.md](../10-architecture/web.md)「运行排查」。

## 验收标准

- [x] 旧文案与结构化条目对应，修改文案不影响编号跳转，筛选不影响全局诊断。
- [x] 同时段重复写入不产生额外样本，跨时段查询能区分缺测、未知和实测零，读取无副作用。
- [x] 未报能力的在线连接仍列出负载，旧服务缺字段时保留原入口。
- [x] 趋势按需加载，切换指标不重复请求，读取失败可独立恢复。全包体积符合既有预算。

## 边界与异常

监控数据仅供排查。筛选无结果不能表示告警已解除。小时窗口只反映采样值，未采样时段不插值。

## 验收结论

2026-12-25 [MonitorLiveTests.cs](../../tests/k-spider-admin-tests/Live/MonitorLiveTests.cs) 在非 UTC 数据库会话核对升级、五分钟去重、过期清理、小时末样本和缺测。[AdapterCatalogApiTests.cs](../../tests/k-spider-admin-tests/AdapterCatalogApiTests.cs) 核对能力缺失、过载、重连与离线。[TrendPanel.test.tsx](../../web/src/features/operations/TrendPanel.test.tsx) 与 [diagnostics.spec.ts](../../web/tests/diagnostics.spec.ts) 覆盖编号边界、告警筛选、键盘访问、重试和窄屏。构建对照见 [web.md](../10-architecture/web.md)「全包体积优化」。
