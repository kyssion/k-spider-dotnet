# 0014 用户系统暂缓：移除 admin 用户控制

> 状态：已确认
> 最后更新：2026-12-14
> 决策人：项目所有者（执行指令）
> 关联：[auth.md](../10-architecture/auth.md)、[admin.md](../10-architecture/admin.md)、[web.md](../10-architecture/web.md)、[0001-auth-login-users.md](../40-specs/0001-auth-login-users.md)、[0003-channel-management.md](../40-specs/0003-channel-management.md)
> 影响：admin 的 Auth / Repository / Hosting / Api、web 页面与 API 客户端、`db/003_auth_tables.sql`（预留）、测试与门禁、安全已知限制

## 背景

v2 首期是内部运维控制台。所有者明确系统暂时不需要用户系统，用户系统整体待定。
认证链路（登录 / 账号 / Cookie 会话 / CSRF）虽已实现，但页面级 302 与 SPA 匿名 fallback
存在契约差异（[issue-tracker.md](../00-overview/issue-tracker.md) #8），权限模型也未确认
（所有登录用户同权）。继续维护半套用户系统会让契约、代码与测试长期处于漂移状态。

## 备选项

| 选项 | 优点 | 代价 |
| --- | --- | --- |
| A. 移除全部用户控制，用户系统待定（选择） | 控制台即开即用；契约与实现收敛；未来用户系统可整体设计 | admin API 全匿名，安全依赖绑定地址与网络隔离；已有认证实现与测试随功能移除 |
| B. 保留登录，仅移除账号管理 | 保留最小访问控制 | 用户系统仍半套，#8 差异与权限模型依旧未确认，维护成本不降 |
| C. 保持现状并修复 302 差异 | 不移除功能 | 与所有者「暂不需要用户系统」的指令冲突 |

## 决策

选择 A。移除 admin 的登录 / 账号管理端点、Cookie 认证、授权与 CSRF 中间件，以及 web
登录 / 账号页面与路由守卫；控制台页面与 API 匿名可访问。安全响应头与 API 异常边界保留
（不属于用户控制）。`db/003_auth_tables.sql` 保留为预留基线，现行代码不使用；用户系统的
回归形态与时间登记为待确认。规格 0001 取消；[auth.md](../10-architecture/auth.md) 保留为
未来设计参考，不再是现行契约。

## 后果

- 正面：内部运维无登录摩擦；契约、代码与测试收敛；用户系统未来可按确认后的权限模型整体设计，不受半套实现束缚。
- 负面（需要接受的代价）：admin REST 与页面全匿名，可达端口者即可读数据与执行暂停 / 取消，必须依赖默认 `127.0.0.1` 绑定与网络隔离，不得暴露到不可信网络；CSRF 防护随会话移除（无凭据会话即无经典 CSRF 面）；审计日志不再携带操作者身份；认证行为测试随功能移除，属范围收缩而非弱化门禁。
- 需要同步修改的位置：admin 的 `Auth/`、`Repository/`、`Hosting/`、`Api/`、`Common/Logging/`、appsettings；web 页面 / 路由 / API 客户端 / E2E；[auth.md](../10-architecture/auth.md)、[admin.md](../10-architecture/admin.md)、[web.md](../10-architecture/web.md)、[system-overview.md](../10-architecture/system-overview.md)、[SECURITY.md](../../SECURITY.md)、[AGENTS.md](../../AGENTS.md)；规格 0001 / 0003；[roadmap.md](../00-overview/roadmap.md)、[issue-tracker.md](../00-overview/issue-tracker.md)、[testing.md](../30-guides/testing.md)。
- 触发重新评估的条件：admin 需要暴露到回环 / 内网之外，或多用户运维与审计需求出现时，重启用户系统设计（先关闭待确认项，再写新 ADR，不复活本决策移除的代码）。
