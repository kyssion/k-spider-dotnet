using System.Net;
using System.Text;
using System.Text.Json;
using KSpider.Admin.Grpc;
using KSpider.Admin.Hosting;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Scheduler;
using KSpider.Admin.WebHosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KSpider.Admin.Tests.TestSupport;

/// <summary>
///     进程内真实 HTTP 管道测试宿主：Kestrel 临时端口 + admin 完整管道 + 内存仓储。
/// </summary>
/// <remarks>
///     <para>
///         复用 AddAdminServices / UseAdminPipeline / MapAdminEndpoints / MapSpaFallback 组合根，
///         只替换数据访问为 Fake 并移除后台循环；安全头、异常边界与匿名访问等行为在真实
///         HTTP 层验证，而不是 mock HttpContext。不引入新的 NuGet 依赖（ASP.NET Core 共享框架）。
///     </para>
///     <para>
///         用户系统已按 ADR 0014 移除：宿主无登录/CSRF 步骤，请求直接匿名发送。
///         HttpClient 关闭自动重定向；每个用例独立 StartAsync/DisposeAsync，临时内容根随宿主销毁。
///     </para>
/// </remarks>
internal sealed class AdminApiHarness : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _contentRoot;

    private AdminApiHarness(
        WebApplication app,
        string contentRoot,
        HttpClient client,
        string baseAddress,
        FakeChannelRepository channels,
        FakeTaskRepository tasks)
    {
        _app = app;
        _contentRoot = contentRoot;
        Client = client;
        BaseAddress = baseAddress;
        Channels = channels;
        Tasks = tasks;
    }

    public NodeConnectionRegistry Registry => _app.Services.GetRequiredService<NodeConnectionRegistry>();

    /// <summary>显式驱动单轮调度，避免在测试中依赖后台节拍。</summary>
    public SchedulerLoop Scheduler => _app.Services.GetRequiredService<SchedulerLoop>();

    /// <summary>手动建单后核对与定时调度共用的内存基准。</summary>
    public ChannelRuntimeCache Runtime => _app.Services.GetRequiredService<ChannelRuntimeCache>();

    public FakeChannelRepository Channels { get; }

    public FakeRawDataRepository RawData => (FakeRawDataRepository)_app.Services.GetRequiredService<IRawDataRepository>();

    public FakeTaskRepository Tasks { get; }

    public HttpClient Client { get; }

    /// <summary>实际监听地址（含端口）。</summary>
    public string BaseAddress { get; }

    /// <summary>
    ///     启动一个完整的 admin HTTP 宿主。
    /// </summary>
    /// <param name="environment">宿主环境。</param>
    /// <param name="configuration">额外配置键。</param>
    public static async Task<AdminApiHarness> StartAsync(
        string environment = "Production",
        IReadOnlyDictionary<string, string?>? configuration = null)
    {
        // 独立内容根 + 最小 SPA 入口：静态托管与 fallback 走真实代码路径。
        var contentRoot = Path.Combine(Path.GetTempPath(), $"kspider-api-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(contentRoot, "wwwroot"));
        await File.WriteAllTextAsync(
            Path.Combine(contentRoot, "wwwroot", "index.html"),
            "<!doctype html><title>k-spider</title>");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = contentRoot,
            EnvironmentName = environment,
        });
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            // Options 启动校验要求非空；仓储全部替换为 Fake，不会真实连接。
            ["Database:ConnectionString"] = "Host=127.0.0.1;Database=unused;Username=unused;Password=unused",
        });
        if (configuration is not null)
        {
            builder.Configuration.AddInMemoryCollection(configuration);
        }

        // 端口 0 由系统分配，避免并行用例与本机服务冲突。
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));

        var channels = new FakeChannelRepository();
        var tasks = new FakeTaskRepository();
        builder.Services.AddAdminServices(builder.Configuration);
        // API 行为测试不跑调度/对账循环，避免周期任务干扰断言。
        builder.Services.RemoveAll<IHostedService>();
        // 后注册覆盖先注册：数据访问全部落在内存 Fake，全程不触真实数据库。
        builder.Services.AddSingleton<IChannelRepository>(channels);
        builder.Services.AddSingleton<ITaskRepository>(tasks);
        builder.Services.AddSingleton<IOverviewRepository>(new FakeOverviewRepository());
        builder.Services.AddSingleton<IRawDataRepository>(new FakeRawDataRepository());

        var app = builder.Build();
        app.UseAdminPipeline();
        app.MapAdminEndpoints();
        app.MapSpaFallback();
        await app.StartAsync();

        var addresses = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>();
        var baseAddress = addresses!.Addresses.First();
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(baseAddress),
        };
        return new AdminApiHarness(app, contentRoot, client, baseAddress, channels, tasks);
    }

    /// <summary>发送 JSON POST 写请求（匿名，无 CSRF）。</summary>
    public Task<HttpResponseMessage> PostJsonAsync(string path, object? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null)
        {
            request.Content = JsonContent(body);
        }

        return Client.SendAsync(request);
    }

    /// <summary>读取响应体 JSON。</summary>
    public static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response)
    {
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        try
        {
            Directory.Delete(_contentRoot, true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响用例结论。
        }
    }

    private static StringContent JsonContent(object body)
    {
        return new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
    }
}
