using KSpider.Admin.Api.Queries;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class ArticleQueryRulesTests
{
    /// <summary>日界不依赖系统时区。转义由仓储完成，这里只裁去外层空白。</summary>
    [TestMethod]
    public void PreservesLiteralKeywordAndUtcBoundaries()
    {
        var filter = ArticleQueryRules.Parse(int.MaxValue, 100, 1, "success", " A!%_b ", "2024-02-29", "9999-12-31");
        Assert.IsNotNull(filter);
        Assert.AreEqual("A!%_b", filter.Keyword);
        Assert.AreEqual(new DateTimeOffset(2024, 2, 28, 16, 0, 0, TimeSpan.Zero), filter.From);
        Assert.AreEqual(new DateTimeOffset(9999, 12, 30, 16, 0, 0, TimeSpan.Zero), filter.To);
        Assert.AreEqual(TimeSpan.Zero, filter.From?.Offset);
        var empty = ArticleQueryRules.Parse(1, 1, null, null, " \t", null, null);
        Assert.AreEqual(new ArticleQueryRules.Filter(null, null, null), empty);
        Assert.IsNotNull(ArticleQueryRules.Parse(1, 1, null, "failed", new string('文', 200), null, null));
        Assert.IsNull(ArticleQueryRules.Parse(1, 1, null, null, new string(' ', 201), null, null));
    }

    [TestMethod]
    [DataRow(0, 1)]
    [DataRow(1, 0)]
    [DataRow(1, 101)]
    public void RejectsInvalidPagesBeforeRepository(int page, int size)
    {
        Assert.IsNull(ArticleQueryRules.Parse(page, size, null, null, null, null, null));
        Assert.IsFalse(ArticleQueryRules.ValidHistory(page, size, null, null, null));
    }

    [TestMethod]
    [DataRow("2026-02-29", null)]
    [DataRow(null, "2026-9-01")]
    [DataRow("2026-09-02", "2026-09-01")]
    [DataRow("0001-01-01", null)]
    public void BadDateIsNotAnUnboundedQuery(string? from, string? to)
    {
        Assert.IsNull(ArticleQueryRules.Parse(1, 1, null, null, null, from, to));
    }

    [TestMethod]
    public void ArticleAndJobFiltersAreIndependent()
    {
        Assert.IsNull(ArticleQueryRules.Parse(1, 1, 0, null, null, null, null));
        Assert.IsNull(ArticleQueryRules.Parse(1, 1, null, "queued", null, null, null));
        Assert.IsNull(ArticleQueryRules.Parse(1, 1, null, null, "文\0字", null, null));
        Assert.IsFalse(ArticleQueryRules.ValidHistory(1, 1, 0, null, null));
        Assert.IsFalse(ArticleQueryRules.ValidHistory(1, 1, null, "unknown", null));
        Assert.IsFalse(ArticleQueryRules.ValidHistory(1, 1, null, null, "success"));
        Assert.IsTrue(ArticleQueryRules.ValidHistory(int.MaxValue, 100, 1, "replay", "paused"));
        Assert.IsTrue(ArticleQueryRules.ValidHistory(1, 1, null, "incremental", "completed"));
    }
}
