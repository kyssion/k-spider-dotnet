using System.Net.Http.Json;
using System.Text.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>相同的 HTTP 断言也用于 PostgreSQL，避免内存仓储的分页结果掩盖 SQL 类型转换错误。</summary>
[TestClass]
public sealed class PaginationTests
{
    /// <summary>各列表各放一行，检查偏移越界时不会把第一页误报为目标页。</summary>
    [TestMethod]
    public async Task LargePagesKeepTotalWithoutReturningFirstPage()
    {
        await using var app = await AdminApiHarness.StartAsync();
        var now = DateTime.UtcNow;
        app.Channels.Seed(new ChannelRecord(1, 1, "测试", "s", "d", "skip", null, "{}", "paused", "{}", now, now));
        app.Tasks.Seed(new SysTaskRecord(1, Guid.NewGuid(), "channel_round", "{}", "success", "{}", now, now));
        app.RawData.Sources.Add(new RawDataSourceRecord(1, 1, "测试", "s", "k", "normal", "success", 0, null, now, now, 1));
        app.RawData.Details.Add(new RawDataDetailRecord(1, 1, "https://example.test/", "d", "k", "normal", "success", 0, null, now, now));
        await AssertPagesAsync(app.Client, CancellationToken.None);
    }

    /// <summary>先验证首行可见，再覆盖乘积达到 2^32 和转为负数的两种溢出。</summary>
    internal static async Task AssertPagesAsync(HttpClient client, CancellationToken ct)
    {
        foreach (var path in new[] { "/api/channels", "/api/tasks", "/api/raw-data/sources", "/api/raw-data/sources/1/details" })
        {
            var first = await client.GetFromJsonAsync<PageResponse<JsonElement>>($"{path}?page=0&pageSize=101", ct);
            Assert.IsNotNull(first, path);
            Assert.AreEqual(1, first.Page, path);
            Assert.AreEqual(100, first.PageSize, path);
            Assert.AreEqual(1L, first.Total, path);
            Assert.HasCount(1, first.Items, path);

            foreach (var page in new[] { 1_073_741_825, int.MaxValue })
            {
                var result = await client.GetFromJsonAsync<PageResponse<JsonElement>>($"{path}?page={page}&pageSize=4", ct);
                Assert.IsNotNull(result, path);
                Assert.AreEqual(page, result.Page, path);
                Assert.AreEqual(4, result.PageSize, path);
                Assert.AreEqual(first.Total, result.Total, path);
                Assert.IsEmpty(result.Items, path);
            }
        }
    }
}
