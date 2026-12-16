using KSpider.Admin.Repository.Models;
using Microsoft.Extensions.Options;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class NodeSelectorTests
{
    [TestMethod]
    public void SelectsCrawlerWithLowestRunningTasks()
    {
        var busy = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var idle = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var nodes = new[]
        {
            new NodeSnapshot(busy, NodeTypes.Crawler, 5, DateTimeOffset.UtcNow),
            new NodeSnapshot(idle, NodeTypes.Crawler, 1, DateTimeOffset.UtcNow),
            new NodeSnapshot(Guid.NewGuid(), NodeTypes.Process, 0, DateTimeOffset.UtcNow),
        };

        var selected = new NodeSelector().Select(nodes);

        Assert.IsNotNull(selected);
        Assert.AreEqual(idle, selected.NodeId);
    }

    [TestMethod]
    public void PlannerFreezesOnlyExecutionParametersAndRequiresOneCompatibleNode()
    {
        var planner = new TaskPlanner(Options.Create(new SchedulerOptions { DefaultBatchLimit = 88 }));
        var channel = new ChannelRecord(1, 2, "新闻", "web.json.list", "web.html.detail", "skip", null, "{}",
            "active", """
            {"other":"private_value","crawl":{"list_url":"https://feed.example.org/news","item_path":"$.items",
             "link_path":"link","detail_host":"news.example.org","detail_path":"#main","batch_limit":3}}
            """, DateTime.UtcNow, DateTime.UtcNow);
        var plan = planner.CreateListRound(channel);
        Assert.AreEqual(channel.UpdateTime, plan.ChannelUpdatedAt);
        Assert.AreEqual(3, plan.Detail.BatchLimit);
        Assert.DoesNotContain("private_value", plan.DetailJson());
        var execution = plan.Detail.Execution!;
        Assert.AreEqual("skip", execution.WriteMode);
        Assert.AreEqual("https://feed.example.org/news", execution.Crawl!.ListUrl);
        var compatible = new NodeSnapshot(Guid.NewGuid(), NodeTypes.Crawler, 2, DateTimeOffset.UtcNow,
            new HashSet<string> { channel.SourceAdapter, channel.DetailAdapter }, 1,
            new HashSet<string> { "feed.example.org", "news.example.org" });
        NodeSnapshot[] incompatible =
        [
            compatible with { RunningTasks = 0, ExecutionVersion = 0 },
            compatible with { RunningTasks = 0, AdapterCodes = new HashSet<string> { channel.SourceAdapter } },
            compatible with { RunningTasks = 0, AdapterCodes = new HashSet<string> { channel.DetailAdapter } },
            compatible with { RunningTasks = 0, AllowedHosts = new HashSet<string> { "feed.example.org" } },
        ];
        var selector = new NodeSelector();
        Assert.IsNull(selector.Select(incompatible, execution));
        Assert.AreEqual(compatible, selector.Select([.. incompatible, compatible], execution));
        var legacy = planner.CreateListRound(channel with
        {
            SourceAdapter = "stats.zxfb.list",
            DetailAdapter = "stats.zxfb.detail",
            ExtraJson = "{}",
        });
        Assert.AreEqual(88, legacy.Detail.BatchLimit);
        Assert.IsNull(selector.Select([compatible], legacy.Detail.Execution));
    }

    [TestMethod]
    public void ReturnsNullWhenNoCrawlerExists()
    {
        var nodes = new[]
        {
            new NodeSnapshot(Guid.NewGuid(), NodeTypes.Process, 0, DateTimeOffset.UtcNow),
        };

        Assert.IsNull(new NodeSelector().Select(nodes));
    }
}
