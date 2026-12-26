using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KSpider.Crawler.Tests.SearchClientLoad;

namespace KSpider.Crawler.Tests;

/// <summary>防止不同分配方式悄悄改变请求量、重复条件合并或资源总额。</summary>
[TestClass]
public sealed class SearchClientLoadTests
{
    private static readonly int[] SkewCounts = [48, 18, 6];

    /// <summary>两组按相同顺序发出相同条件，各端均有六个单日请求，只有宽查询的归属变化。</summary>
    [TestMethod]
    public void ClientMixPreservesSearchKeys()
    {
        var equal = Burst(false).ToArray();
        var skew = Burst(true).ToArray();
        Assert.HasCount(90, equal);
        Assert.HasCount(90, equal.DistinctBy(q => (q.Word, q.Days, q.Offset)).ToArray());
        CollectionAssert.AreEqual(equal.Select(q => q with { Client = 0 }).ToArray(), skew.Select(q => q with { Client = 0 }).ToArray());
        foreach (var batch in new[] { equal, skew })
        {
            Assert.IsTrue(batch.All(q => q.Offset >= 0 && q.Days + q.Offset <= 90));
            for (var i = 0; i < 3; i++)
            {
                var own = batch.Where(q => q.Client == i).ToArray();
                Assert.AreEqual(6, own.Count(q => q.Narrow));
                Assert.AreEqual(batch == equal ? 24 : SkewCounts[i], own.Count(q => !q.Narrow));
            }
            var cells = batch.GroupBy(q => (q.Days, Short: q.Word.Length == 2, q.Hits)).ToArray();
            Assert.HasCount(12, cells);
            Assert.IsTrue(cells.All(g => g.Count() == (g.Key.Days == 1 ? 3 : 12)));
        }
    }

    /// <summary>用同一个长词的两种日期范围验证预留名额只按日期选择，不跟着客户端或词长走。</summary>
    [TestMethod]
    public void ClientReservationsFollowDates()
    {
        var wide = Burst(false).First(q => q.Word == "美光科技");
        var day = wide with { Days = 1 };
        var other = wide with { Client = 1 };
        using var separate = new Slots(Plan.Separate);
        using var shared = new Slots(Plan.Shared);
        using var split = new Slots(Plan.ByDate);
        Assert.AreEqual(12, separate.Available);
        Assert.AreEqual(4, separate.For(wide).CurrentCount);
        Assert.AreNotSame(separate.For(wide), separate.For(other));
        Assert.AreSame(separate.For(wide), separate.For(day));
        Assert.AreEqual(12, shared.For(wide).CurrentCount);
        Assert.AreSame(shared.For(day), shared.For(other));
        Assert.AreEqual(11, split.For(other).CurrentCount);
        Assert.AreSame(split.For(other), split.For(wide with { Word = "中国" }));
        Assert.AreEqual(1, split.For(day).CurrentCount);
        Assert.AreSame(split.For(day), split.For(day with { Client = 2, Word = "美光" }));
    }
}
