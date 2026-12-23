# k-spider-grpc

admin 与 crawler 共享的 gRPC 契约项目：`Protos/scheduler.proto` + Grpc.Tools 生成代码。

> 调度流 v1 的决策见 [0023-schedule-v1.md](../../docs/20-adr/0023-schedule-v1.md)。
> 机制与状态机见 [distributed.md](../../docs/10-architecture/distributed.md)，项目决策见
> [0008-grpc-contract-project.md](../../docs/20-adr/0008-grpc-contract-project.md)。

节点注册能力扩展见 [0016-adapter-registry.md](../../docs/20-adr/0016-adapter-registry.md)。任务 JSON 校验与节点执行能力见 [0018-channel-execution.md](../../docs/20-adr/0018-channel-execution.md)。

## 使用方式

- admin / crawler 通过 ProjectReference 引用；不要复制 proto 或手写消息 DTO。
- `dotnet build` 自动调用 Grpc.Tools 生成代码，生成文件在 `obj/`，不要手改。
- 契约测试在 `tests/k-spider-grpc-tests/`；改 proto 后补消息 round-trip。

变更流程见 [add-a-feature.md](../../docs/30-guides/add-a-feature.md) 的 gRPC 契约说明。
