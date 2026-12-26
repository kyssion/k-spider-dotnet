using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>用可控的查询边界验证读者归组，不依赖数据库速度或固定延时。</summary>
[TestClass]
public sealed class ArticleSearchQueueTests
{
    private static readonly ArticleSearchQueue.Key Search = new(1, 20, null, null, "同一关键词");

    private static PageResult<ArticleView> Page(int count) => new([], 1, 20, count);

    /// <summary>已经开始的查询不能供后来者复用，下一组只查一次，结束后也不能命中旧快照。</summary>
    [TestMethod]
    public async Task OnlyPendingReadersShareTheNextSnapshot()
    {
        var queue = new ArticleSearchQueue();
        var first = new TaskCompletionSource<PageResult<ArticleView>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.ReadAsync(Search, _ => first.Task, default);
        var calls = 0;
        Task<PageResult<ArticleView>> Read(CancellationToken _) =>
            Task.FromResult(Page(Interlocked.Increment(ref calls) + 1));
        var waiting = Enumerable.Range(0, 12).Select(_ => queue.ReadAsync(Search, Read, default)).ToArray();
        Assert.AreEqual(0, calls);
        first.SetResult(Page(1));
        Assert.AreEqual(1L, (await active).Total);
        foreach (var result in await Task.WhenAll(waiting).WaitAsync(TimeSpan.FromSeconds(5)))
        {
            Assert.AreEqual(2L, result.Total);
        }
        Assert.AreEqual(1, calls);
        Assert.AreEqual(3L, (await queue.ReadAsync(Search, Read, default)).Total);
    }

    /// <summary>不同条件的请求无需等待，尤其不能用客户端大小写转换代替数据库的比较规则。</summary>
    [TestMethod]
    public async Task EveryFilterAndPageIsIndependent()
    {
        var queue = new ArticleSearchQueue();
        var first = new TaskCompletionSource<PageResult<ArticleView>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = Search with { Text = "I" };
        var midnight = new DateTimeOffset(2026, 9, 1, 16, 0, 0, TimeSpan.Zero);
        var active = queue.ReadAsync(key, _ => first.Task, default);
        foreach (var other in new[] { key with { Page = 2 }, key with { Size = 10 }, key with { Channel = 1 },
                     key with { Status = "failed" }, key with { Text = "i" },
                     key with { PublishedFrom = midnight }, key with { PublishedTo = midnight } })
        {
            var page = await queue.ReadAsync(other, _ => Task.FromResult(Page(2)), default).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual(2L, page.Total);
        }
        first.SetResult(Page(1));
        Assert.AreEqual(1L, (await active).Total);
    }

    /// <summary>取消一名等候者不影响同组其他人，上轮失败也不能传播给下一组。</summary>
    [TestMethod]
    public async Task FailedScanAndCancelledReaderDoNotPoisonTheNextGroup()
    {
        var queue = new ArticleSearchQueue();
        var first = new TaskCompletionSource<PageResult<ArticleView>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.ReadAsync(Search, _ => first.Task, default);
        using var stop = new CancellationTokenSource();
        var gone = queue.ReadAsync(Search, token =>
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(Page(2));
        }, stop.Token);
        var remaining = queue.ReadAsync(Search, _ => Task.FromResult(Page(3)), default);
        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => gone);
        first.SetException(new InvalidOperationException("模拟查询失败"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => active);
        Assert.AreEqual(2L, (await remaining.WaitAsync(TimeSpan.FromSeconds(5))).Total);
    }

    /// <summary>最后一人取消时，等候组不应发起 SQL，执行组必须向驱动传递取消并允许新查询推进。</summary>
    [TestMethod]
    public async Task LastReaderCancelsOnlyItsOwnGroup()
    {
        var queue = new ArticleSearchQueue();
        using var running = new CancellationTokenSource();
        using var waiting = new CancellationTokenSource();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = queue.ReadAsync(Search, async token =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return Page(1);
            }
            finally
            {
                if (token.IsCancellationRequested)
                {
                    stopped.TrySetResult();
                }
            }
        }, running.Token);
        var calls = 0;
        var pending = queue.ReadAsync(Search, _ => Task.FromResult(Page(++calls)), waiting.Token);
        await waiting.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        var later = queue.ReadAsync(Search, _ => Task.FromResult(Page(3)), default);
        await running.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => active);
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(3L, (await later.WaitAsync(TimeSpan.FromSeconds(5))).Total);
        Assert.AreEqual(0, calls);
    }
}
