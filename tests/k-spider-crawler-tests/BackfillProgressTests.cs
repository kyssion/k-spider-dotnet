using KSpider.Crawler.Engine;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>不依赖数据库和时钟即可核对预算与批末错误的优先级。</summary>
[TestClass]
public sealed class BackfillProgressTests
{
    /// <summary>推迟只耗额外预算，穿插健康资源不会重置此前累计的推迟次数。</summary>
    [TestMethod]
    public void BudgetsAreIndependent()
    {
        var progress = new BackfillProgress(2, null);
        for (var n = 0; n < 31; n++)
        {
            Assert.IsTrue(progress.CanTake);
            progress.Record(new(DetailDisposition.Deferred));
        }
        progress.Record(new(DetailDisposition.Saved));
        Assert.IsTrue(progress.CanTake);
        progress.Record(new(DetailDisposition.Deferred));
        Assert.IsFalse(progress.CanTake);
        progress.ThrowIfFailed();
    }

    /// <summary>任一实际尝试都必须扣次。批末只根据本轮出现过的故障决定是否失败。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void IsolationOutranksContentInEitherOrder(bool isolateFirst)
    {
        var progress = new BackfillProgress(3, null);
        progress.Record(new(isolateFirst ? DetailDisposition.Isolated : DetailDisposition.Failed));
        progress.Record(new(isolateFirst ? DetailDisposition.Failed : DetailDisposition.Isolated));
        Assert.IsTrue(progress.CanTake);
        progress.Record(new(DetailDisposition.Saved));
        Assert.IsFalse(progress.CanTake);
        Assert.ThrowsExactly<DetailWriteException>(progress.ThrowIfFailed);
    }

    /// <summary>列表中断、未发出的请求和已发出的故障按出现顺序保留原对象，后续隔离不能替换它。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void EarliestRequestFailureSurvivesIsolation(bool listFailed)
    {
        var list = listFailed ? new InvalidDataException("列表中断") : null;
        var wait = new HttpRequestException("尚未放行");
        var progress = new BackfillProgress(2, list);
        progress.Record(new(DetailDisposition.Deferred, wait));
        progress.Record(new(DetailDisposition.Failed, new HttpRequestException("来源失败")));
        Assert.IsTrue(progress.CanTake);
        progress.Record(new(DetailDisposition.Isolated));
        Assert.IsFalse(progress.CanTake);
        Assert.AreSame((Exception?)list ?? wait, Assert.Throws<Exception>(progress.ThrowIfFailed));
    }
}
