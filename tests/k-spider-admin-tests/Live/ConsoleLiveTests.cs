using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Hosting;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.WebHosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>在临时 schema 上通过真实 HTTP 请求验收控制台，不读取开发库业务表。</summary>
[TestClass]
[TestCategory("Live")]
public sealed class ConsoleLiveTests
{
    private static readonly string[] TaskStatuses = ["pushing", "pushed", "running", "success", "cancelled", "push_failed", "run_failed", "abandoned"];

    /// <summary>用不等量的状态分布区分聚合错误，包含同一时刻的失败和更晚的成功。</summary>
    [TestMethod]
    public Task OverviewCountsAndLatestFailuresAreReadOnly() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        var empty = await client.GetFromJsonAsync<OverviewResponse>("/api/overview", ct);
        Assert.IsNotNull(empty);
        Assert.AreEqual(8, empty.Tasks.ByStatus.Count);
        Assert.IsTrue(empty.Tasks.ByStatus.Values.All(count => count == 0));
        Assert.IsEmpty(empty.RecentFailures);
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('总览','总览');
            INSERT INTO channel(category_id, channel_name, source_adapter, detail_adapter, status)
            SELECT 1, '渠道' || n, 'list','detail', s FROM
                unnest(ARRAY['active','paused','paused','retired']) WITH ORDINALITY AS channels(s,n);
            INSERT INTO sys_node(node_id,node_type,status)
            SELECT gen_random_uuid(), 'crawler', s FROM unnest(ARRAY['online','offline','offline']) AS nodes(s);
            INSERT INTO sys_task(node_id,task_type,task_detail,status,update_time)
            SELECT gen_random_uuid(),'channel_round','{"channel_id":1}',s,
                now() - (20 - n / 2) * interval '1 minute'
            FROM unnest(ARRAY['pushing','pushed','running','cancelled','push_failed','run_failed',
                'abandoned','push_failed','run_failed','abandoned','push_failed','run_failed',
                'abandoned','push_failed','run_failed','abandoned','success']) WITH ORDINALITY AS jobs(s,n)
            ORDER BY n;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var result = await client.GetFromJsonAsync<OverviewResponse>("/api/overview", ct);
        Assert.IsNotNull(result);
        Assert.AreEqual(new ChannelOverview(4, 1, 2, 1), result.Channels);
        Assert.AreEqual(new NodeOverview(3, 1, 2), result.Nodes);
        Assert.AreEqual(17L, result.Tasks.Total);
        Assert.AreEqual(8, result.Tasks.ByStatus.Count);
        foreach (var status in TaskStatuses)
        {
            Assert.AreEqual(status is "push_failed" or "run_failed" or "abandoned" ? 4L : 1L, result.Tasks.ByStatus[status], status);
        }
        CollectionAssert.AreEqual(Enumerable.Range(7, 10).Reverse().Select(id => (long)id).ToArray(),
            result.RecentFailures.Select(failure => failure.TaskId).ToArray());
        Assert.IsTrue(result.RecentFailures.All(f => f.Status is "push_failed" or "run_failed" or "abandoned"));
        // 同时检查注册端点，防止写端点误返回 404 造成假阳性。
        var overview = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(endpoint => endpoint.RoutePattern.RawText == "/api/overview");
        Assert.AreEqual("GET", overview.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods.Single());
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Patch })
        {
            using var request = new HttpRequestMessage(method, "/api/overview");
            using var response = await client.SendAsync(request, ct);
            // SPA 的 API 兜底对没有匹配端点的请求固定返回 404。
            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        }
    });

    /// <summary>不可解析的旧任务不能阻断其他渠道恢复，也不能导致排障页面整体失败。</summary>
    [TestMethod]
    public Task MalformedHistoryIsIsolatedFromHealthyChannels() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra,create_time) VALUES
              (gen_random_uuid(),'channel_round','{"channel_id":7}','success','{}','2026-01-01 08:00+08'),
              (gen_random_uuid(),'channel_round','{"channel_id":"7"}','run_failed','{"fail_count":2}','2026-01-02 08:00+08'),
              (gen_random_uuid(),'channel_round','{"channel_id":null}','abandoned','{"fail_count":"bad"}',now()),
              (gen_random_uuid(),'channel_round','{"channel_id":"999999999999999999999"}','push_failed','{}',now());
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var last = await services.GetRequiredService<ITaskRepository>().GetLastRunTimesAsync(ct);
        Assert.AreEqual(1, last.Count);
        Assert.AreEqual(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), last[7]);
        var result = await client.GetFromJsonAsync<OverviewResponse>("/api/overview", ct);
        Assert.IsNotNull(result);
        Assert.AreEqual(4L, result.Tasks.Total);
        Assert.AreEqual(3, result.RecentFailures.Count);
        Assert.AreEqual(2, result.RecentFailures.Single(row => row.ChannelId == 7).FailCount);
        Assert.AreEqual(2, result.RecentFailures.Count(row => row.ChannelId == 0 && row.FailCount == 0));
    });

    /// <summary>跨页期间即使前一行已转终态，也不能跳过同时间戳的剩余任务。</summary>
    [TestMethod]
    public Task StaleReaderContinuesAcrossEqualTimestamps() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,update_time)
            SELECT gen_random_uuid(),'channel_round','{}','run_failed',
                   '2026-01-01 08:00:00.123456+08'::timestamptz + (n / 4) * interval '1 microsecond'
            FROM generate_series(1, 5) AS n
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<ITaskRepository>();
        var cutoff = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var first = await store.FindStaleAsync(cutoff, 2, ct);
        Assert.AreEqual(2L, first[^1].Id);
        await using var complete = new NpgsqlCommand("UPDATE sys_task SET status='success' WHERE id=1", db);
        await complete.ExecuteNonQueryAsync(ct);
        var next = await store.FindStaleAsync(cutoff, 3, ct, (first[^1].UpdateTime, first[^1].Id));
        Assert.AreEqual(3, next.Count);
        Assert.AreEqual(3L, next[0].Id);
        Assert.AreEqual(4L, next[1].Id);
        Assert.AreEqual(5L, next[2].Id);
        Assert.AreEqual(first[^1].UpdateTime.AddTicks(10), next[^1].UpdateTime);
    });

    // 禁用调度循环，测试只观察显式写入的快照。销毁 Web 宿主后再回收本次创建的 schema。
    private static async Task WithConsoleAsync(Func<HttpClient, NpgsqlConnection, IServiceProvider, CancellationToken, Task> verify)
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
