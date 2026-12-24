using KSpider.Admin.Hosting;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.WebHosting;

var builder = WebApplication.CreateBuilder(args);

// 配置优先级：appsettings → appsettings.{环境} → K_SPIDER__ 前缀环境变量 → 代码默认值。
builder.Configuration.AddEnvironmentVariables("K_SPIDER__");

// REST 与 gRPC 使用分离监听端点：REST HTTP/1.1，gRPC HTTP/2（ADR 0022）。
builder.WebHost.ConfigureKestrel(KestrelEndpointConfiguration.Configure);

// 注册 admin 组合根：Options、PostgreSQL 仓储、任务/调度/对账服务、gRPC、
// 查询服务与后台循环；用户系统已按 ADR 0014 暂缓移除，REST 匿名可访问。
builder.Services.AddAdminServices(builder.Configuration);

// 构建 DI 容器与请求管道；AddAdminServices 注册的后台服务从这里开始具备启动条件。
var app = builder.Build();

// 安装请求管道：异常边界 → 安全响应头 → 静态资源（无认证/CSRF，ADR 0014）。
app.UseAdminPipeline();
// 映射 REST（渠道/任务/节点/总览/原始数据）、健康检查与 gRPC 调度端点。
app.MapAdminEndpoints();
// 非 /api、/grpc 的未命中路径回退到 SPA；保证前端客户端路由刷新可恢复。
app.MapSpaFallback();

// 启动 Kestrel 与所有 IHostedService（调度、对账、节点健康、任务清理）。
// 先验证数据库写入前提。配置错误要在开始接单前暴露。
try
{
    await app.Services.GetRequiredService<PostgresOperationsRepository>().CheckSchemaAsync(CancellationToken.None);
}
catch (KDbException ex) when (ex.InnerException is SchemaMismatchException mismatch)
{
    // 结构缺失是可诊断的部署错误，明确返回失败而不触发运行时崩溃转储。
    Console.Error.WriteLine(mismatch.Message);
    Environment.ExitCode = 1;
    await app.DisposeAsync();
    return;
}
await app.RunAsync();
