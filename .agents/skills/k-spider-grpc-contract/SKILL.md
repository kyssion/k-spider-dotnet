---
name: k-spider-grpc-contract
description: >-
  修改 src/k-spider-grpc 的 proto、生成代码或契约测试时的流程与易漏项：
  v1 兼容边界、Grpc.Tools 生成方式、admin / crawler 引用、字段 / 错误码 / 流控、
  契约测试与文档同步。任务涉及 scheduler.proto、TaskDispatch / TaskResult 或 gRPC 契约时使用。
---

# gRPC 契约变更

> 机制见 [distributed.md](../../../docs/10-architecture/distributed.md)「gRPC 双向流」；
> 项目决策见 [0008-grpc-contract-project.md](../../../docs/20-adr/0008-grpc-contract-project.md)
> 与 [0022-node-transport.md](../../../docs/20-adr/0022-node-transport.md)。
> 项目入口见 [k-spider-grpc/README.md](../../../src/k-spider-grpc/README.md)。

## 先确认

- v1 见 [0023-schedule-v1.md](../../../docs/20-adr/0023-schedule-v1.md)。变更契约前先登记并确认。
- `task_detail` / `extra` 按上述分布式文档核对 JSON 字段与类型。
- admin 与 crawler 只通过 ProjectReference 引用契约，不复制消息 DTO。

## 改 proto

1. 改 `src/k-spider-grpc/Protos/scheduler.proto`。
2. `dotnet build` 自动调用 Grpc.Tools 生成代码；不要手改 `obj/` 生成文件。
3. 补 `tests/k-spider-grpc-tests/` 的字段兼容与消息往返测试，跨端行为补服务测试。
4. 同步 [distributed.md](../../../docs/10-architecture/distributed.md)、新增 ADR 与
   [roadmap.md](../../../docs/00-overview/roadmap.md)「M2」；契约确认前保留【待确认】。
5. 运行 `./scripts/verify.sh`。

## 易漏

- 只改 proto，不改契约测试与文档；
- 在 admin / crawler 里另写一份消息类型；
- 重用已发布的编号或绕过兼容性校验；
- 忘记 admin / crawler 的 ProjectReference 或解决方案登记。
