# 0011. 远程采集节点接入

> 状态：已实现
> 最后更新：2026-12-30
> 关联 ADR：[0022-node-transport.md](../20-adr/0022-node-transport.md)

## 目标

部署人员可以开放节点专用入口，控制台保持本机访问。

## 非目标

不恢复账号系统，不替部署方签发证书。

## 用户场景

采集机连接管理机领取任务。连接中断后，另一台兼容节点可以接手原任务，值班人员仍能从本机取消。

## 契约

见 [distributed.md](../10-architecture/distributed.md)。

## 验收标准

- [x] 拒绝对外绑定控制台和不完整的远程配置。
- [x] 缺失或错误令牌无法注册，合法 TLS 节点可以收发，节点端口不可读取管理 API 和静态资源。

## 边界与异常

断线重连只保留当前连接，过期回报不能覆盖重派结果。

## 验收结论

2026-12-30 补测无效注册、确认帧写入中断、旧流退出和同标识恢复，见 [issue-tracker.md](../00-overview/issue-tracker.md) #91。

2026-12-23 通过。[NodeAccessTests.cs](../../tests/k-spider-admin-tests/NodeAccessTests.cs) 与 [RuleTests.cs](../../tests/k-spider-crawler-tests/RuleTests.cs) 覆盖两端配置拒绝路径。[NodeRecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/NodeRecoveryLiveTests.cs) 使用回环 TLS、两个 gRPC 客户端与独立 PostgreSQL，验证缺失及错误令牌、首帧错误、管理面隔离、错误节点回复、探测超时、断线重派、旧代次失效、同标识重连与取消。另在回环明文模式启动一个 admin 与两个 crawler 进程，两个节点均成功注册，前端 Live E2E 三项通过。

2026-12-24 在 macOS ARM64 管理端与 Ubuntu ARM64 的两个采集进程间补验。使用独立测试库、SSH 转发的数据库套接字和直连的 TLS 调度端口。错误令牌未能注册。强制终止管理端、在同一临时信任根下更换服务端证书并重启后，原采集进程以相同节点 ID 重连。停掉持有者后，第二个采集进程收到新代次并尝试接单。隔离库触发器在接单时阻止进入外站请求，核对旧代次条件更新影响零行、控制台取消返回 204。带在线节点停机的离线镜像回归见 [NodeRecoveryLiveTests.cs](../../tests/k-spider-admin-tests/Live/NodeRecoveryLiveTests.cs)。未验证生产证书链、真实业务库直连与跨地域网络。
