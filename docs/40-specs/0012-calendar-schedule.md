# 0012. 日历调度

> 状态：已实现
> 最后更新：2026-12-23
> 关联 ADR：[0023-schedule-v1.md](../20-adr/0023-schedule-v1.md)

## 目标

运营人员可以在渠道表单配置工作日时刻，并从列表核对时区。

## 非目标

不增加独立任务系统或逐次补跑队列。

## 用户场景

运营人员希望只在上海时间周一至周五上午采集，恢复服务后无需逐次补发积压任务。

## 契约

见 [distributed.md](../10-architecture/distributed.md)。

## 验收标准

- [x] 已有固定间隔可继续保存，非法组合拒绝，日历配置可读回。
- [x] 跨时区、夏令时、漏跑、同一分钟重复扫描符合契约。

## 边界与异常

未知时区与非法表达式返回 400 validation，单个坏渠道不影响其余渠道。

## 验收结论

2026-12-23 通过。[CalendarScheduleTests.cs](../../tests/k-spider-admin-tests/CalendarScheduleTests.cs) 覆盖固定 UTC 时刻、日历语法、回拨与跳时、配置生效边界和漏跑合并。[ConfigurationApiTests.cs](../../tests/k-spider-admin-tests/ConfigurationApiTests.cs) 验证拒绝非法组合及读回配置。[ConfigurationDialog.test.tsx](../../web/src/features/channels/ConfigurationDialog.test.tsx) 和 [schedule.test.ts](../../web/src/features/channels/schedule.test.ts) 验证编辑与摘要。未以真实时钟等待跨季切换。
