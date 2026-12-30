using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Abstractions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    private static readonly string[] TaskStatuses = ["pushing", "pushed", "running", "success", "cancelled", "push_failed", "run_failed", "abandoned"];

    /// <summary>穿过真实 SQL 和参数绑定，检查数据库没有把大偏移量缩回 int。</summary>
    [TestMethod]
    public Task LargePagesUseBigintOffsets() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','s','d');
            INSERT INTO sys_task(node_id,task_type,task_detail,status) VALUES (gen_random_uuid(),'channel_round','{}','success');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter) VALUES (1,'k','s','raw','d');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            VALUES (1,1,'k','https://example.test/','d','raw');
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        await PaginationTests.AssertPagesAsync(client, ct);
    });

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
}
