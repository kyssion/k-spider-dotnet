using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Process.Tests;

/// <summary>离线检验每行的计数归属，提交和回滚边界由数据库用例核实。</summary>
[TestClass]
public sealed class ArticleBatchProgressTests
{
    /// <summary>空批不推进，只有跳过也须占用扫描名额，且不产生拒写报告。</summary>
    [TestMethod]
    public void SkippedRowOnlyAdvancesScan()
    {
        var progress = new ArticleBatchProgress();
        Assert.AreEqual(0, progress.Scanned);
        Assert.AreEqual(0L, progress.LastId);

        progress.Record(12, new(ArticleRowStatus.Skipped));

        Assert.AreEqual(1, progress.Scanned);
        Assert.AreEqual(12L, progress.LastId);
        Assert.AreEqual(1, progress.Skipped);
        Assert.AreEqual(0, progress.Succeeded);
        Assert.AreEqual(0, progress.Failed);
        Assert.IsNull(progress.CommittedFailure());
    }

    /// <summary>轮转领取可能回到小编号。隔离按实际顺序保留首因，不能混入内容计数。</summary>
    [TestMethod]
    public void MixedOutcomesUseScanOrderForCursorAndFirstRejection()
    {
        var first = new PostgresException("首次拒写", "ERROR", "ERROR", "23514");
        var second = new PostgresException("再次拒写", "ERROR", "ERROR", "22012");
        var progress = new ArticleBatchProgress();
        progress.Record(8, new(ArticleRowStatus.Succeeded));
        progress.Record(9, new(ArticleRowStatus.Isolated, first));
        progress.Record(10, new(ArticleRowStatus.Failed));
        progress.Record(1, new(ArticleRowStatus.Skipped));
        progress.Record(2, new(ArticleRowStatus.Isolated, second));

        Assert.AreEqual(5, progress.Scanned);
        Assert.AreEqual(2L, progress.LastId);
        Assert.AreEqual(1, progress.Succeeded);
        Assert.AreEqual(1, progress.Failed);
        Assert.AreEqual(1, progress.Skipped);
        var error = progress.CommittedFailure();
        Assert.IsNotNull(error);
        Assert.AreSame(first, error.InnerException);
        Assert.AreEqual(2, error.IsolatedCount);
    }
}
