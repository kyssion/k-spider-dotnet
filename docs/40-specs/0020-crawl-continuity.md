# 0020. 采集连续性与重叠建单

> 状态：已实现
> 最后更新：2026-12-30
> 关联 ADR：[0033-crawl-continuity.md](../20-adr/0033-crawl-continuity.md)

## 目标

限制信号在节点间生效，其他主机的待办继续推进。操作员能解释列表中断位置，重叠启动期间同一渠道不重复建单。

## 非目标

不扩展站点访问权限，不尝试通过验证页，不提供跨库协同、管理端之间的节点路由或高可用切换。

## 用户场景

渠道换源后仍有旧站点积压。旧站点要求等待时，操作员需要确认新站点是否仍有产出。列表中间出现重复页或写入异常时，需要区分未扫描、未提交和已确认保存。部署时新旧管理端可能短时重叠。

## 验收标准

- [x] 429 响应体超限时仍遵守等待期限，另一节点不能提前访问。
- [x] 识别已登记的 200 验证页后不写入错误内容，限制期内不重复请求。
- [x] 受阻的历史详情不阻塞当前合规主机，冷却结束后能补齐。
- [x] 重复中间页不遮蔽后续新键，预算、去重、扫描上界均生效。
- [x] 第二页明确拒写时保留第一页，能定位失败位置，旧派发不能覆盖新进度。
- [x] 两个管理端共用同一库时不能对同渠道重复建单，后续到期可再执行。

## 边界与异常

原始复现见 [issue-tracker.md](../00-overview/issue-tracker.md) 第 33 至 38 项。验收仅使用仓库登记的响应、模拟 HTTP 状态及隔离数据库。

## 验收结论

2026-12-24 使用本机 PostgreSQL 16.11 隔离库。将六项复现用例移入基线 `c1096d5` 的独立副本，含两种队列长度共七例，均复现原问题。修复后复核结果见问题追踪中各项对应的测试。

- [ContinuityLiveTests.cs](../../tests/k-spider-crawler-tests/ContinuityLiveTests.cs) 覆盖前五项，包括内置列表与规则来源切换、首屏解析异常、提交阶段异常和已提交页保护。[DispatchLiveTests.cs](../../tests/k-spider-crawler-tests/DispatchLiveTests.cs)、[DiscoveryLiveTests.cs](../../tests/k-spider-crawler-tests/DiscoveryLiveTests.cs) 复核旧派发失权和满窗口计数。[ReleaseTests.cs](../../tests/k-spider-crawler-tests/ReleaseTests.cs) 核对成功响应的字节限制。
- [RequestLiveTests.cs](../../tests/k-spider-crawler-tests/RequestLiveTests.cs) 另核对发送前取消、正文受限时的发布顺序和短暂归还故障。隔离方式见 [testing.md](../30-guides/testing.md)「crawler PostgreSQL Live」。
- [SchedulingLiveTests.cs](../../tests/k-spider-admin-tests/Live/SchedulingLiveTests.cs) 用独立管理端服务容器和模拟下行复核第六项，覆盖间隔与日历计划。[PostgresRepositoryLiveTests.cs](../../tests/k-spider-admin-tests/Live/PostgresRepositoryLiveTests.cs) 另核对旧冲突数据下的重试保护。
- 运行保障通过真实接口核对旧报告和未知结果，[operations.spec.ts](../../web/tests/operations.spec.ts)、[recovery.spec.ts](../../web/tests/recovery.spec.ts) 通过离线浏览器核对展示。测试范围见 [testing.md](../30-guides/testing.md)。
