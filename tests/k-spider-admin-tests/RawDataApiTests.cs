using System.Net;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>通过真实 HTTP 管道检查筛选绑定、只读边界与载荷形态。</summary>
[TestClass]
public sealed class RawDataApiTests
{
    private const string Sources = "/api/raw-data/sources";

    [TestMethod]
    public async Task SourceFiltersReachRepositoryWithoutExposingPayloadInList()
    {
        await using var app = await AdminApiHarness.StartAsync();
        var now = DateTime.UtcNow;
        app.RawData.Sources.Add(new RawDataSourceRecord(1, 3, "快讯", "feed", "a&b", "normal", "success",
            2, [255, 0], now, now, 2));
        using var list = await app.Client.GetAsync(Sources +
            "?pageSize=101&categoryId=2&channelId=3&adapter=feed&recordKey=a%26b&hasDetail=true&execStatus=success&dataStatus=normal");
        list.EnsureSuccessStatusCode();
        Assert.AreEqual(new RawDataSourceQuery(1, 101, 3, ExecStatus: "success", DataStatus: "normal",
            CategoryId: 2, Adapter: "feed", RecordKey: "a&b", HasDetail: true), app.RawData.LastQuery);
        using var page = await AdminApiHarness.ReadJsonAsync(list);
        Assert.AreEqual(100, page.RootElement.GetProperty("pageSize").GetInt32());
        var row = page.RootElement.GetProperty("items")[0];
        Assert.AreEqual(2L, row.GetProperty("detailCount").GetInt64());
        Assert.IsFalse(row.TryGetProperty("rawBase64", out _));
        Assert.IsFalse(row.TryGetProperty("raw", out _));

        using var source = await app.Client.GetAsync($"{Sources}/1");
        using var detail = await AdminApiHarness.ReadJsonAsync(source);
        Assert.AreEqual("/wA=", detail.RootElement.GetProperty("rawBase64").GetString());
        Assert.AreEqual(2L, detail.RootElement.GetProperty("detailCount").GetInt64());
    }

    [TestMethod]
    public async Task RejectsInvalidQueriesAndWrites()
    {
        await using var app = await AdminApiHarness.StartAsync();
        foreach (var invalid in new[] { "execStatus=bad", "dataStatus=invalid", "hasDetail=invalid",
                     "from=2026-12-16T00:00:00Z&to=2026-12-15T00:00:00Z" })
        {
            using var response = await app.Client.GetAsync($"{Sources}?{invalid}");
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.IsNull(app.RawData.LastQuery);
        Assert.AreEqual(HttpStatusCode.NotFound, (await app.Client.GetAsync($"{Sources}/42/details")).StatusCode);
        // 不存在的 API 方法进入项目统一的 404 fallback；对真实存在的记录也不能写入。
        var now = DateTime.UtcNow;
        app.RawData.Sources.Add(new RawDataSourceRecord(42, 3, "快讯", "feed", "k", "normal", "success",
            1, [1], now, now));
        Assert.AreEqual(HttpStatusCode.NotFound, (await app.Client.DeleteAsync($"{Sources}/42")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await app.Client.PostAsync("/api/raw-data/details/42", null)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await app.Client.GetAsync($"{Sources}/42")).StatusCode);
        Assert.IsEmpty(app.RawData.Details);
    }
}
