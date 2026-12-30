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
    private static async Task WithConsoleAsync(Func<HttpClient, NpgsqlConnection, IServiceProvider, CancellationToken, Task> verify,
        Action<IServiceCollection>? configure = null)
    {
        var source = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_DB");
        if (string.IsNullOrWhiteSpace(source))
        {
            Assert.Inconclusive("需要有独立 schema 创建权限的 K_SPIDER_LIVE_DB");
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var schema = $"console_{Guid.NewGuid():N}";
        var db = new NpgsqlConnectionStringBuilder(source) { SearchPath = schema, Pooling = false };
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(ct);
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection);
        await create.ExecuteNonQueryAsync(ct);
        try
        {
            foreach (var file in new[] { "001_business_tables.sql", "002_sys_tables.sql" })
            {
                var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", file), ct);
                await using var ddl = new NpgsqlCommand(sql, connection);
                await ddl.ExecuteNonQueryAsync(ct);
            }
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration["Database:ConnectionString"] = db.ConnectionString;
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
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
