using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class ConfigurationApiTests
{
    private const string Categories = "/api/channel-categories";
    private const string Channels = "/api/channels";

    [TestMethod]
    public async Task CategoryMovePreservesDescendantsAndRejectsCycles()
    {
        await using var app = await AdminApiHarness.StartAsync();
        var root = new CategoryInput(null, "站点", 1, "active");
        var child = root with { ParentId = 1, Name = "新闻" };
        using var created = await app.Client.PostAsJsonAsync(Categories, root);
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var location = created.Headers.Location;
        Assert.IsNotNull(location);
        Assert.AreEqual("站点", (await app.Client.GetFromJsonAsync<CategoryListItem>(location))!.Path);
        Assert.AreEqual(HttpStatusCode.Conflict, (await app.Client.PostAsJsonAsync(Categories, root)).StatusCode);
        using var response = await AdminApiHarness.ReadJsonAsync(created);
        Assert.AreEqual(1L, response.RootElement.GetProperty("id").GetInt64());
        Assert.AreEqual(HttpStatusCode.Created, (await app.Client.PostAsJsonAsync(Categories, child)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await app.Client.DeleteAsync($"{Categories}/1")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await app.Client.PutAsJsonAsync($"{Categories}/1",
            root with { ParentId = 2 })).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await app.Client.PostAsJsonAsync(Categories,
            root with { Name = "a/b" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await app.Client.PutAsJsonAsync($"{Categories}/1",
            root with { Name = "来源" })).StatusCode);
        var tree = await app.Client.GetFromJsonAsync<CategoryListItem[]>(Categories);
        Assert.AreEqual("来源/新闻", tree!.Single(item => item.Id == 2).Path);
        Assert.AreEqual(HttpStatusCode.NoContent, (await app.Client.DeleteAsync($"{Categories}/2")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await app.Client.DeleteAsync($"{Categories}/2")).StatusCode);
    }

    [TestMethod]
    public async Task ChannelRejectsInvalidConfigurationAndProtectsHistory()
    {
        await using var app = await AdminApiHarness.StartAsync();
        app.Channels.SeedCategory(new ChannelCategoryRecord(1, null, "站点", "site", 0, "active"));
        app.Channels.Adapters.Add(new AdapterOption("news", "新闻", "source"));
        var adapters = await app.Client.GetFromJsonAsync<AdapterOption[]>("/api/crawler-adapters");
        Assert.AreEqual("news", adapters!.Single().Code);
        var input = new ChannelInput(1, "快讯", "news", "news", "skip", null, "paused", "{}", "{}");
        foreach (var bad in new[]
        {
            input with { SourceAdapter = "unknown" }, input with { DetailAdapter = "bad" },
            input with { RetentionDays = 0 }, input with { ExtraJson = "[]" },
            input with { ScheduleJson = """{"enabled":true,"cron":"0 9 * * 1-5","timezone":"Mars/Test"}""" },
            input with { ScheduleJson = """{"enabled":true,"cron":"0 9 * * 1-5","timezone":"UTC","interval_seconds":30}""" },
            input with { ScheduleJson = """{"enabled":true}""" }, input with { Status = "retired" },
        })
        {
            Assert.AreEqual(HttpStatusCode.BadRequest, (await app.Client.PostAsJsonAsync(Channels, bad)).StatusCode);
        }

        Assert.IsEmpty(app.Channels.Channels);
        Assert.AreEqual(HttpStatusCode.Created, (await app.Client.PostAsJsonAsync(Channels, input)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await app.Client.PostAsJsonAsync(Channels, input)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await app.Client.DeleteAsync($"{Categories}/1")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await app.Client.PutAsJsonAsync($"{Channels}/1",
            input with { ChannelName = "实时", RetentionDays = 30 })).StatusCode);
        Assert.AreEqual(30, app.Channels.Channels.Single().RetentionDays);
        Assert.AreEqual("实时", app.Channels.Channels.Single().ChannelName);
        var calendar = input with { ScheduleJson = """{"enabled":true,"cron":"0 9 * * 1-5","timezone":"Asia/Shanghai"}""" };
        using var changed = await app.Client.PutAsJsonAsync($"{Channels}/1", calendar);
        Assert.AreEqual(HttpStatusCode.NoContent, changed.StatusCode);
        var saved = await app.Client.GetFromJsonAsync<System.Text.Json.JsonElement>($"{Channels}/1");
        Assert.AreEqual(calendar.ScheduleJson, saved.GetProperty("scheduleJson").GetString());
        app.Channels.ReferencedChannels.Add(1);
        Assert.AreEqual(HttpStatusCode.Conflict, (await app.Client.DeleteAsync($"{Channels}/1")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await app.Client.PutAsJsonAsync($"{Channels}/1",
            input with { Status = "retired" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.Conflict, (await app.Client.PutAsJsonAsync($"{Channels}/1", input)).StatusCode);
        Assert.AreEqual("retired", app.Channels.Channels.Single().Status);
        Assert.AreEqual(HttpStatusCode.Created, (await app.Client.PostAsJsonAsync(Channels,
            input with { ChannelName = "删除测试" })).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await app.Client.DeleteAsync($"{Channels}/2")).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await app.Client.GetAsync($"{Channels}/2")).StatusCode);
    }

    [TestMethod]
    public async Task MixedAdaptersRequireValidRulesBeforeSaving()
    {
        await using var app = await AdminApiHarness.StartAsync();
        app.Channels.SeedCategory(new ChannelCategoryRecord(1, null, "站点", "site", 0, "active"));
        app.Channels.Adapters.Add(new AdapterOption("web.json.list", "列表", "source"));
        app.Channels.Adapters.Add(new AdapterOption("web.html.detail", "详情", "detail"));
        var rule = """
            {"crawl":{"list_url":"https://feed.example.org/","item_path":"$.data","link_path":"url",
            "detail_path":"#article","detail_host":"news.example.org","batch_limit":2}}
            """;
        var input = new ChannelInput(1, "新闻", "web.json.list", "web.html.detail", "skip", null, "paused", "{}", rule);
        foreach (var bad in new[] { "{}", rule.Replace("https://", "http://"), rule.Replace("batch_limit", "script") })
        {
            using var failure = await app.Client.PostAsJsonAsync(Channels, input with { ExtraJson = bad });
            Assert.AreEqual(HttpStatusCode.BadRequest, failure.StatusCode);
        }
        Assert.IsEmpty(app.Channels.Channels);
        using var created = await app.Client.PostAsJsonAsync(Channels, input);
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        Assert.AreEqual(rule, app.Channels.Channels.Single().ExtraJson);
    }

    /// <summary>通过真实配置接口建单，确认独立预算只用于 skip 且重派保留原始值。</summary>
    [TestMethod]
    public async Task SavedDiscoveryLimitSurvivesDispatchWithoutChangingDetailBudget()
    {
        await using var app = await AdminApiHarness.StartAsync();
        app.Channels.SeedCategory(new ChannelCategoryRecord(1, null, "站点", "site", 0, "active"));
        app.Channels.Adapters.Add(new AdapterOption("web.json.list", "列表", "source"));
        app.Channels.Adapters.Add(new AdapterOption("web.html.detail", "详情", "detail"));
        const string rule = """
            {"crawl":{"list_url":"https://feed.example.org/","item_path":"$.data","link_path":"url",
            "detail_path":"#article","detail_host":"news.example.org","batch_limit":20,"discovery_limit":10000}}
            """;
        var input = new ChannelInput(1, "追新", "web.json.list", "web.html.detail", "skip", null, "active", "{}", rule);
        using var invalidMode = await app.Client.PostAsJsonAsync(Channels, input with { WriteMode = "overwrite" });
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidMode.StatusCode);
        using var invalidLimit = await app.Client.PostAsJsonAsync(Channels, input with { ExtraJson = rule.Replace("10000", "10001") });
        Assert.AreEqual(HttpStatusCode.BadRequest, invalidLimit.StatusCode);
        using var created = await app.Client.PostAsJsonAsync(Channels, input);
        Assert.AreEqual(HttpStatusCode.Created, created.StatusCode);
        var planner = new TaskPlanner(Options.Create(new SchedulerOptions()));
        var plan = planner.CreateListRound(app.Channels.Channels.Single());
        var snapshot = plan.DetailJson();
        var retry = TaskDetail.ReadForDispatch(snapshot);
        Assert.IsNotNull(retry);
        Assert.AreEqual(20, retry.BatchLimit);
        Assert.AreEqual(10000, retry.Execution?.Crawl?.DiscoveryLimit);
        Assert.IsNull(TaskDetail.ReadForDispatch(snapshot.Replace("10000", "10001")));
    }

    private sealed record CategoryListItem(long Id, string Path);
}
