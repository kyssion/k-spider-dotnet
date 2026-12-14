using KSpider.Admin.Api.Endpoints;
using KSpider.Admin.Grpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KSpider.Admin.Hosting;

/// <summary>
///     admin 端点映射。
/// </summary>
/// <remarks>
///     用户系统已按 ADR 0014 暂缓移除：无认证/账号端点，全部 REST 匿名可访问。
/// </remarks>
public static class AdminEndpointExtensions
{
    /// <summary>
    ///     映射 REST、健康检查与 gRPC 端点。
    /// </summary>
    /// <param name="app">Web 应用。</param>
    public static WebApplication MapAdminEndpoints(this WebApplication app)
    {
        // 渠道分类/渠道启停、任务查询/取消、节点列表与总览。
        app.MapManagementEndpoints();
        // 原始数据 source/detail 只读浏览。
        app.MapRawDataEndpoints();

        // 健康检查不需要登录，供部署探针使用；内部仍执行数据库检查。
        app.MapHealthChecks("/api/health").AllowAnonymous();
        // 节点 gRPC Connect 流；节点认证/TLS 仍待部署层补齐，因此先匿名暴露。
        app.MapGrpcService<SchedulerGrpcService>().AllowAnonymous();

        return app;
    }
}
