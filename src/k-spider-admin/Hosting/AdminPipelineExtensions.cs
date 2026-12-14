using KSpider.Admin.Api;
using KSpider.Admin.Common;
using KSpider.Admin.WebHosting;
using Microsoft.AspNetCore.Builder;

namespace KSpider.Admin.Hosting;

/// <summary>
///     admin HTTP 管道。
/// </summary>
/// <remarks>
///     用户系统已按 ADR 0014 暂缓移除：无认证、授权与 CSRF 中间件，端点匿名可访问；
///     安全依赖绑定地址与网络隔离。安全响应头与异常边界不属于用户控制，保留。
/// </remarks>
public static class AdminPipelineExtensions
{
    /// <summary>
    ///     安装异常边界、安全头与静态文件管道。
    /// </summary>
    /// <param name="app">Web 应用。</param>
    public static WebApplication UseAdminPipeline(this WebApplication app)
    {
        // 最外层异常边界：把未处理异常统一转成 ApiError，避免泄露堆栈。
        app.UseMiddleware<ApiExceptionMiddleware>();
        // 为所有响应补安全头（Referrer-Policy、X-Content-Type-Options 等）。
        app.UseMiddleware<SecurityHeadersMiddleware>();
        // 托管 wwwroot 构建产物；assets 长缓存，index.html 禁止缓存。
        app.UseAdminStaticFiles();
        return app;
    }
}
