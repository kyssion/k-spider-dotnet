using System.Text.Json;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Grpc.Scheduler;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Repository;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

// 只扫描本版本编译进 crawler 的实现。离线检查不创建宿主，也不读取数据库。
var registry = AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly);
if (args is ["--list-adapters"])
{
    Console.WriteLine(JsonSerializer.Serialize(registry.Entries));
    return;
}

var synchronizeOnly = args is ["--sync-adapters"];
if (!synchronizeOnly && args.Any(arg => arg is "--sync-adapters" or "--list-adapters"))
{
    throw new ArgumentException("请单独使用 --list-adapters 或 --sync-adapters");
}

var builder = Host.CreateApplicationBuilder(synchronizeOnly ? [] : args);
builder.Configuration.AddEnvironmentVariables(prefix: "K_SPIDER__");
builder.Services.AddSingleton(registry);
builder.Services.AddSingleton(new CrawlDomains(builder.Configuration.GetSection("Crawler:AllowedHosts").Get<string[]>(),
    builder.Configuration.GetValue<bool>("Crawler:AllowFakeIp")));
builder.Services.AddSingleton<CrawlerRegistration>();
builder.Services.AddSingleton<IAdapterCatalog>(_ =>
    new PostgresAdapterCatalog(builder.Configuration["Database:ConnectionString"]));
builder.Services.AddHostedService<AdapterStartup>();

// 部署命令只登记目录。正常启动时，AdapterStartup 成功后才允许节点接单。
if (!synchronizeOnly)
{
    builder.Services.AddSingleton(_ => AdminChannel.Create(
        builder.Configuration["Crawler:AdminAddress"] ?? "http://127.0.0.1:5095",
        builder.Configuration["Crawler:NodeToken"]));
    builder.Services.AddSingleton(sp => new Scheduler.SchedulerClient(sp.GetRequiredService<Grpc.Net.Client.GrpcChannel>()));
    builder.Services.AddSingleton(_ => new RoundRepository(builder.Configuration["Database:ConnectionString"]
        ?? throw new InvalidOperationException("请配置 Database:ConnectionString")));
    builder.Services.AddSingleton(sp => HttpGateway.CreateClient(sp.GetRequiredService<CrawlDomains>()));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<HttpGateway>();
    builder.Services.AddSingleton<ChannelBindings>();
    builder.Services.AddSingleton<RoundEngine>();
    builder.Services.AddSingleton(sp => ActivatorUtilities.CreateInstance<NodeJobs>(sp,
        builder.Configuration.GetValue("Crawler:MaxConcurrentJobs", 4)));
    builder.Services.AddHostedService<CrawlerWorker>();
}

using var host = builder.Build();
if (synchronizeOnly)
{
    await host.StartAsync();
    await host.StopAsync();
}
else
{
    await host.RunAsync();
}
