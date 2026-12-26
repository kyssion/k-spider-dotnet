using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Common;
using KSpider.Crawler.Parser;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>用正式翻页地址和解析出的网页键，在默认离线门禁复核同一批发稿及中断边界。</summary>
[TestClass]
public sealed class FlashCadenceTests
{
    /// <summary>首轮已覆盖登记双页。逐次派发核对已读集合，避免不同稿件相互抵消造成计数假通过。</summary>
    [TestMethod]
    [DataRow("glh")]
    [DataRow("thsFlash")]
    public void FlashCadenceMatchesParser(string name)
    {
        var registry = new ChannelBindings(AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly));
        var parser = (FlashParser)registry.Rules(RuleTests.Preset(name).SourceAdapter);
        foreach (var interval in new[] { 60, 120, 240 })
        {
            foreach (var interrupt in new[] { false, true })
            {
                Replay(parser, new FlashCadence(name), interval, interrupt);
            }
        }
    }

    private static void Replay(FlashParser parser, FlashCadence run, int interval, bool interrupt)
    {
        var feed = run.Feed;
        var seen = feed.Expected([]).Keys.ToHashSet();
        var calls = 0;
        long? cursor = null;
        var prior = seen.Count;
        foreach (var step in run.Poll(interval, interrupt))
        {
            if (!step.Retry)
            {
                prior = seen.Count;
            }
            var resume = step.Retry && parser.UsesCursor;
            Assert.AreEqual(resume, step.Resume.HasValue);
            if (!resume)
            {
                cursor = null;
            }
            for (var page = resume ? 2 : 1; page <= 2; page++)
            {
                var url = parser.Page(feed.Snapshot.Crawl!, page, cursor);
                calls++;
                var response = feed.Read(url, page, step.Resume ?? feed.Total);
                // 失败的第二页不产生键，格隆汇的重派只能沿用第一页返回的游标。
                if (step.Failed && page == 2)
                {
                    break;
                }
                var result = parser.ReadPage(response, url, cursor);
                Assert.HasCount(feed.Size, result.Rows);
                cursor = result.Next;
                foreach (var row in result.Rows)
                {
                    var key = RecordKey.Create("web", 1, row.Address, null);
                    if (seen.Add(key))
                    {
                        run.Observe(key, step.Second);
                    }
                }
            }
            Assert.AreEqual(step.Added, seen.Count - prior);
            Assert.IsTrue(seen.SetEquals(feed.Expected(step.Missing).Keys), $"虚拟秒={step.Second}");
        }
        run.Check(interval, interrupt, calls);
    }
}
