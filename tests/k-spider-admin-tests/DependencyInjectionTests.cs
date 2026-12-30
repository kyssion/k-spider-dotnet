using KSpider.Admin.Api.Queries;
using KSpider.Admin.Grpc;
using KSpider.Admin.Hosting;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class DependencyInjectionTests
{
    /// <summary>直接解析仓储也必须经过容量校验，不能绕过组合根静默回退到默认值。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(129)]
    public async Task RepositoryRejectsInvalidCapacity(int capacity)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Configuration["Database:ConnectionString"] = "Host=localhost;Database=test";
        builder.Services.AddAdminServices(builder.Configuration);
        builder.Services.Configure<SchedulerOptions>(o => o.MaxInFlightPerNode = capacity);
        await using var app = builder.Build();
        var error = Assert.ThrowsExactly<OptionsValidationException>(() => app.Services.GetRequiredService<ITaskRepository>());
        Assert.AreEqual(typeof(SchedulerOptions), error.OptionsType);
        StringAssert.Contains(error.Message, nameof(SchedulerOptions.MaxInFlightPerNode));
    }

    [TestMethod]
    public async Task AdminServiceGraphResolves()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development",
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:ConnectionString"] = "Host=localhost;Database=k_spider;Username=test;Password=test",
        });
        builder.Services.AddAdminServices(builder.Configuration);

        await using var app = builder.Build();

        Assert.IsNotNull(app.Services.GetRequiredService<IAdminTaskService>());
        Assert.IsNotNull(app.Services.GetRequiredService<IReconciliationService>());
        Assert.IsNotNull(app.Services.GetRequiredService<INodeDirectory>());
        Assert.IsNotNull(app.Services.GetRequiredService<INodeDispatcher>());
        Assert.IsNotNull(app.Services.GetRequiredService<IProbeService>());
        Assert.IsNotNull(app.Services.GetRequiredService<ChannelQueryService>());
        Assert.IsNotNull(app.Services.GetRequiredService<OverviewQueryService>());
        Assert.IsNotNull(app.Services.GetRequiredService<RawDataQueryService>());
        Assert.IsTrue(app.Services.GetRequiredService<IEnumerable<IHostedService>>()
            .Any(service => service is SchedulerLoop));
        // 不能为 HTTP 再创建一个调度循环，否则初始化和建单锁会彼此独立。
        Assert.AreSame(app.Services.GetRequiredService<SchedulerLoop>(),
            app.Services.GetServices<IHostedService>().OfType<SchedulerLoop>().Single());
        Assert.IsNotNull(app.Services.GetRequiredService<NodeConnectionRegistry>());
        Assert.IsNotNull(app.Services.GetRequiredService<SchedulerGrpcService>());
        Assert.IsNotNull(app.Services.GetRequiredService<DatabaseHealthCheck>());
    }
}
