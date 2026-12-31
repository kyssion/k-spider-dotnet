using System.Net;
using KSpider.Admin.Hosting;
using KSpider.Admin.WebHosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>各控制台场景共用此测试类和 Live 分类，每例独立启动 HTTP 宿主并隔离数据库。</summary>
[TestClass]
[TestCategory("Live")]
public sealed partial class ConsoleLiveTests
{
    /// <summary>禁用后台调度，避免干扰场景写入。先关闭 Web 宿主，再回收本例的 schema。</summary>
    private static Task WithConsoleAsync(Func<HttpClient, NpgsqlConnection, IServiceProvider, CancellationToken, Task> verify,
        Action<IServiceCollection>? configure = null) =>
        LiveDatabase.WithSchemaAsync(async (connectionString, connection, ct) =>
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration["Database:ConnectionString"] = connectionString;
            builder.Services.AddAdminServices(builder.Configuration);
            builder.Services.RemoveAll<IHostedService>();
            configure?.Invoke(builder.Services);
            builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
            await using var app = builder.Build();
            app.UseAdminPipeline().MapAdminEndpoints().MapSpaFallback();
            await app.StartAsync(ct);
            try
            {
                using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                await verify(client, connection, app.Services, ct);
            }
            finally
            {
                await app.StopAsync(CancellationToken.None);
            }
        });
}
