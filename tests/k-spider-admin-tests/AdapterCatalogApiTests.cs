using System.Net;
using System.Net.Http.Json;
using Grpc.Core;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Grpc;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tests.TestSupport;
using KSpider.Grpc.Scheduler;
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
        using var old = app.Registry.Register(nodeId, "crawler", null, writer, ["news"]);
        using var legacy = app.Registry.Register(Guid.NewGuid(), "crawler", null, writer);
        using var empty = app.Registry.Register(Guid.NewGuid(), "crawler", null, writer, []);
        using var other = app.Registry.Register(Guid.NewGuid(), "process", null, writer);

        var response = await app.Client.GetFromJsonAsync<AdapterCatalogView>(Catalog);
        Assert.IsNotNull(response);
        Assert.AreEqual(3, response.OnlineCount);
        Assert.AreEqual(2, response.ReportedCount);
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
        app.Registry.MarkOffline(nodeId);
        var offline = await app.Client.GetFromJsonAsync<AdapterCatalogView>(Catalog);
        Assert.IsTrue(offline!.Items.All(item => item.SupportingNodeIds.Count == 0));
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
        Assert.IsTrue(registry.TryGetConnection(id, out var current));
        Assert.AreSame(original, current);
    }

    private sealed class Writer : IServerStreamWriter<AdminMessage>
    {
        public WriteOptions? WriteOptions { get; set; }
        public Task WriteAsync(AdminMessage message) => throw new AssertFailedException("查看目录不应发送指令");
    }
}
