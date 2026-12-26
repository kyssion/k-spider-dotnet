using KSpider.Crawler.Channel;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>按虚拟时刻驱动真实派发。用已提交资源和原文第一次同时可见的时刻计延迟，失败的第二次请求也计成本。</summary>
    [TestMethod]
    [DataRow("glh", 60, false)]
    [DataRow("glh", 60, true)]
    [DataRow("glh", 120, false)]
    [DataRow("glh", 120, true)]
    [DataRow("glh", 240, false)]
    [DataRow("glh", 240, true)]
    [DataRow("thsFlash", 60, false)]
    [DataRow("thsFlash", 60, true)]
    [DataRow("thsFlash", 120, false)]
    [DataRow("thsFlash", 120, true)]
    [DataRow("thsFlash", 240, false)]
    [DataRow("thsFlash", 240, true)]
    public async Task FlashCadenceBalancesPersistedKeys(string name, int interval, bool interrupt)
    {
        var run = new FlashCadence(name);
        var feed = run.Feed;
        await SweepFlashAsync(feed, feed.Total, []);
        Dispatch? pending = null;
        var calls = 0;
        foreach (var step in run.Poll(interval, interrupt))
        {
            Assert.AreEqual(step.Retry, pending is not null);
            var task = pending is null
                ? await StartFlashAsync(feed.Snapshot)
                : await RedispatchFlashAsync(pending);
            calls += await ReadFlashWindowAsync(feed, task, interrupt: step.Failed, resume: step.Resume);
            // 同花顺重派时先前成功的一页仍计入任务读取，但已写的键不会再次贡献新增。
            await CheckFlashWindowAsync(feed, task, step.Added, step.Missing, interrupted: step.Failed,
                reread: step.Retry && !feed.Cursor ? feed.Size : 0, observe: key => run.Observe(key, step.Second));
            pending = step.Failed ? task : null;
        }
        Assert.IsNull(pending);
        var stats = run.Check(interval, interrupt, calls);
        Console.WriteLine($"轮询核对 来源={name} 间隔秒={interval} 重派={interrupt} 请求={stats.Calls} " +
            $"仍缺={stats.Missing} 分钟内={stats.WithinMinute} 延迟中位秒={stats.Median} " +
            $"延迟P95秒={stats.P95} 最长秒={stats.Maximum} 延迟合计秒={stats.Sum}");
    }
}
