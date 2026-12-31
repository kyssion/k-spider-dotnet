using System.Text.Json;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>主机冷却与异域回填有不同的适用范围，按任务快照和重派入口分别核对。</summary>
[TestClass]
public sealed class RedispatchContextTests
{
    /// <summary>仅有可靠快照的自动追新需要复核目标。旧包和手动重试都不能从现渠道推断列表主机。</summary>
    [TestMethod]
    [DataRow("run_failed", "skip", false, true, 1)]
    [DataRow("run_failed", "overwrite", false, true, 0)]
    [DataRow("run_failed", "append", false, true, 0)]
    [DataRow("run_failed", null, false, false, 0)]
    [DataRow("run_failed", "skip", true, false, 0)]
    [DataRow("push_failed", "skip", false, false, 0)]
    [DataRow("running", "skip", false, false, 0)]
    public void OnlyAutomaticBackfillReadsTarget(string status, string? mode, bool manual, bool checkHost, int lookups)
    {
        var directory = new FakeNodeDirectory();
        var target = Guid.NewGuid();
        const string list = "stats.zxfb.list";
        const string detail = "stats.zxfb.detail";
        const int version = ChannelExecution.CurrentVersion;
        directory.Add(new NodeSnapshot(target, NodeTypes.Crawler, 0, DateTimeOffset.UtcNow,
            new HashSet<string> { list, detail, "other.detail" }, version,
            new HashSet<string> { ChannelExecution.StatsHost, "History.Example" }));
        var execution = mode is null ? null : new ChannelExecution(version, list, detail, mode, null);
        var json = JsonSerializer.Serialize(new TaskDetail(7, RoundTypes.List, 5, Execution: execution), ChannelExecution.Json);
        var retry = RedispatchContext.Read(json, status, manual);
        Assert.AreEqual(7L, retry.ChannelId);
        Assert.AreEqual(checkHost ? ChannelExecution.StatsHost : null, retry.ListHost);
        var capabilities = new RetryNodeCapabilities(directory).Read(target, retry);
        Assert.AreEqual(lookups, directory.Lookups);
        if (lookups == 0)
        {
            Assert.IsNull(capabilities);
            return;
        }
        Assert.IsNotNull(capabilities);
        CollectionAssert.AreEquivalent(new[] { ChannelExecution.StatsHost, "history.example" }, capabilities.Value.Hosts);
        CollectionAssert.AreEquivalent(new[] { list, detail, "other.detail" }, capabilities.Value.Codes);
    }

    /// <summary>规则来源按第一页主机等待，不能用详情主机代替。</summary>
    [TestMethod]
    public void RetryUsesListHostFromFrozenRule()
    {
        var execution = ChannelExecution.FromChannel("web.json.list", "web.html.detail", "skip", """
            {"crawl":{"list_url":"https://feed.example.org/news","item_path":"$.items","link_path":"link",
                      "detail_host":"news.example.org","detail_path":"#main"}}
            """);
        var json = JsonSerializer.Serialize(new TaskDetail(7, RoundTypes.List, 5, Execution: execution), ChannelExecution.Json);
        var retry = RedispatchContext.Read(json, "run_failed", false);
        Assert.AreEqual("feed.example.org", retry.ListHost);
        Assert.AreEqual(execution, retry.Backfill);
    }
}
