using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using Grpc.Core;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Grpc;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tests.TestSupport;
using KSpider.Grpc.Scheduler;
using KSpider.Grpc.Execution;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class AdapterCatalogApiTests
{
    private const string Catalog = "/api/crawler-adapters/catalog";

    [TestMethod]
    public async Task CatalogAggregatesChannelRolesAndOnlyCurrentCrawlerConnections()
    {
        await using var app = await AdminApiHarness.StartAsync();
        var row = new AdapterCatalogRow("news", "资讯", "source", "parser", "说明", DateTime.UtcNow,
            5, "快讯", true, true);
        app.Channels.Catalog.Add(row);
        app.Channels.Catalog.Add(row with { ChannelId = 6, AsDetail = false });
        app.Channels.Catalog.Add(row with { Code = "legacy", ChannelId = null, ChannelName = null });
        var writer = new Writer();
        var nodeId = Guid.NewGuid();
        using var old = app.Registry.Register(nodeId, "crawler", null, writer, ["news"], 1, ["news.example.org"]);
        using var legacy = app.Registry.Register(Guid.NewGuid(), "crawler", null, writer);
        using var empty = app.Registry.Register(Guid.NewGuid(), "crawler", null, writer, []);
        using var other = app.Registry.Register(Guid.NewGuid(), "process", null, writer);

        old.Touch(2);
        legacy.Touch(7);
        var response = await app.Client.GetFromJsonAsync<AdapterCatalogView>(Catalog);
        Assert.IsNotNull(response);
        Assert.AreEqual(3, response.OnlineCount);
        Assert.AreEqual(3, response.NodeLoads.Count);
        Assert.AreEqual(7, response.NodeLoads.Single(n => n.NodeId == legacy.NodeId).RunningTasks);
        var load = response.NodeLoads.Single(n => n.NodeId == nodeId);
        Assert.AreEqual(old.Snapshot().LastSeen, load.LastSeen);
        Assert.AreEqual(2, load.RunningTasks);
        Assert.AreEqual(4, load.MaxInFlight);
        Assert.AreEqual(2, response.ReportedCount);
        var execution = response.ExecutionNodes.Single(node => node.NodeId == nodeId);
        Assert.AreEqual(1u, execution.ExecutionVersion);
        Assert.AreEqual("news.example.org", execution.AllowedHosts.Single());
        var news = response.Items.Single(item => item.Code == "news");
        Assert.AreEqual(nodeId, news.SupportingNodeIds.Single());
        Assert.AreEqual(2, news.Channels.Count);
        Assert.IsTrue(news.Channels[0].AsSource && news.Channels[0].AsDetail);
        Assert.IsEmpty(response.Items.Single(item => item.Code == "legacy").Channels);

        using var replacement = app.Registry.Register(nodeId, "crawler", null, writer, ["legacy"]);
        app.Registry.Unregister(old);
        var reconnected = await app.Client.GetFromJsonAsync<AdapterCatalogView>(Catalog);
        Assert.IsEmpty(reconnected!.Items.Single(item => item.Code == "news").SupportingNodeIds);
        Assert.AreEqual(nodeId, reconnected.Items.Single(item => item.Code == "legacy").SupportingNodeIds.Single());
        Assert.AreEqual(0, reconnected.NodeLoads.Single(n => n.NodeId == nodeId).RunningTasks);
        var newConnection = reconnected.ExecutionNodes.Single(node => node.NodeId == nodeId);
        Assert.AreEqual(0u, newConnection.ExecutionVersion);
        Assert.IsEmpty(newConnection.AllowedHosts);
        app.Registry.MarkOffline(nodeId);
        var offline = await app.Client.GetFromJsonAsync<AdapterCatalogView>(Catalog);
        Assert.IsTrue(offline!.Items.All(item => item.SupportingNodeIds.Count == 0));
        Assert.IsFalse(offline.NodeLoads.Any(n => n.NodeId == nodeId));
        Assert.AreEqual(HttpStatusCode.NotFound, (await app.Client.PostAsync(Catalog, null)).StatusCode);
    }

    [TestMethod]
    public void InvalidCapabilitiesCannotDisplaceAnActiveConnection()
    {
        var registry = new NodeConnectionRegistry(TimeProvider.System);
        var id = Guid.NewGuid();
        var writer = new Writer();
        using var original = registry.Register(id, "crawler", null, writer, ["feed"]);
        foreach (string[] codes in new string[][] { ["a", "a"], [" "], ["bad "] })
        {
            var error = Assert.ThrowsExactly<RpcException>(() => registry.Register(id, "crawler", null, writer, codes));
            Assert.AreEqual(StatusCode.InvalidArgument, error.StatusCode);
        }
        Assert.ThrowsExactly<RpcException>(() => registry.Register(id, "process", null, writer, []));
        Assert.ThrowsExactly<RpcException>(() =>
            registry.Register(id, "crawler", null, writer, ["feed"], 1, ["*.example.org"]));
        Assert.IsTrue(registry.TryGetConnection(id, out var current));
        Assert.AreSame(original, current);
    }

    [TestMethod]
    public async Task DowngradedConnectionCannotReceiveSelectedTask()
    {
        var registry = new NodeConnectionRegistry(TimeProvider.System);
        var id = Guid.NewGuid();
        var writer = new Writer();
        var execution = ChannelExecution.FromChannel("stats.zxfb.list", "stats.zxfb.detail", "skip", "{}");
        string[] codes = [execution.SourceAdapter, execution.DetailAdapter];
        using var first = registry.Register(id, "crawler", null, writer, codes, 1, [ChannelExecution.StatsHost]);
        Assert.IsTrue(first.Snapshot().CanExecute(execution));
        using var oldVersion = registry.Register(id, "crawler", null, writer, codes);
        var dispatcher = new GrpcNodeDispatcher(registry, Options.Create(new GrpcOptions()),
            NullLogger<GrpcNodeDispatcher>.Instance);
        var detail = new TaskDetail(1, "list", 1, Execution: execution);
        var plan = new TaskPlan(1, TaskTypes.ChannelRound, detail);
        var request = new DispatchRequest(1, plan.TaskType, plan.DetailJson(), DispatchToken.New(), execution);
        Assert.IsFalse(await dispatcher.DispatchAsync(id, request, CancellationToken.None));
    }

    /// <summary>保存时校验入口和字段，派发时必须在同一连接上同时满足两个编码与全部域名。</summary>
    [TestMethod]
    [DataRow("wscn")]
    [DataRow("eastmoney")]
    [DataRow("glh")]
    [DataRow("thsFlash")]
    public void JsonArticleCapabilitiesRequireBothRolesAndHosts(string name)
    {
        using var presets = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "news-presets.json")));
        var item = presets.RootElement.GetProperty(name);
        var execution = ChannelExecution.FromChannel(item.GetProperty("source").GetString()!, item.GetProperty("detail").GetString()!,
            "skip", JsonSerializer.Serialize(new { crawl = item.GetProperty("rule") }));
        var rule = execution.Crawl!;
        string[] codes = [execution.SourceAdapter, execution.DetailAdapter];
        var hosts = new[] { rule.Page(1).Host, rule.DetailHost ?? rule.Page(1).Host }.Distinct().ToArray();
        var registry = new NodeConnectionRegistry(TimeProvider.System);
        bool Allows(string[] adapters, string[] allowed)
        {
            using var connection = registry.Register(Guid.NewGuid(), "crawler", null, new Writer(), adapters, 1, allowed);
            return connection.Snapshot().CanExecute(execution);
        }
        Assert.IsTrue(Allows(codes, hosts));
        Assert.IsFalse(Allows([codes[0], "web.json.detail"], hosts));
        Assert.IsFalse(Allows(["web.json.list", codes[1]], hosts));
        foreach (var host in hosts)
        {
            Assert.IsFalse(Allows(codes, hosts.Where(h => h != host).ToArray()));
        }
        foreach (var wrong in new[]
        {
            execution with { SourceAdapter = "web.json.list" },
            execution with { DetailAdapter = "web.json.detail" },
            execution with { SourceAdapter = codes[1], DetailAdapter = codes[0], Crawl = null },
            execution with { Crawl = rule with { DetailHost = "example.org" } },
            execution with { Crawl = rule with { ListUrl = rule.ListUrl + "&extra=1" } },
            execution with { Crawl = rule with { LinkPath = rule.LinkPath == "url" ? "route" : "url" } },
            execution with { Crawl = rule with { DetailPath = "$.other" } },
            execution with { Crawl = rule with { MaxPages = rule.MaxPages == 1 ? 2 : 1 } },
        })
        {
            Assert.ThrowsExactly<FormatException>(wrong.Validate);
        }
    }

    private sealed class Writer : IServerStreamWriter<AdminMessage>
    {
        public WriteOptions? WriteOptions { get; set; }
        public Task WriteAsync(AdminMessage message) => throw new AssertFailedException("查看目录不应发送指令");
    }
}
