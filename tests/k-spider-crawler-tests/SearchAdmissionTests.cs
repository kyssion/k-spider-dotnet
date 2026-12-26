using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static KSpider.Crawler.Tests.SearchAdmission;

namespace KSpider.Crawler.Tests;

/// <summary>独立于数据库响应速度，验证排队时取消、期限消耗和名额归还。</summary>
[TestClass]
public sealed class SearchAdmissionTests
{
    /// <summary>已到期或等到期的请求都不能在稍后释放名额时发出。</summary>
    [TestMethod]
    public async Task ExpiredRequestsNeverStart()
    {
        using var slots = new SemaphoreSlim(0, 1);
        var clock = Stopwatch.StartNew();
        var budget = TimeSpan.FromMilliseconds(30);
        Task Unexpected(CancellationToken _) => throw new AssertFailedException("超期请求仍被发送");
        var queued = await ReadAsync(slots, clock, clock.Elapsed, budget, Unexpected, CancellationToken.None);
        Assert.AreEqual(new Observation(Outcome.BeforeSend, 30, 30), queued);
        slots.Release();
        var late = await ReadAsync(slots, clock, clock.Elapsed - 2 * budget, budget, Unexpected, CancellationToken.None);
        Assert.AreEqual(queued, late);
        Assert.AreEqual(1, slots.CurrentCount);
    }

    /// <summary>外部取消与期限超时分开。排队取消不得归还未取得的名额，在途取消不得泄漏名额。</summary>
    [TestMethod]
    public async Task CancellationKeepsSlotOwnership()
    {
        using var slots = new SemaphoreSlim(1, 1);
        using var active = new CancellationTokenSource();
        using var waiting = new CancellationTokenSource();
        var clock = Stopwatch.StartNew();
        var budget = TimeSpan.FromSeconds(15);
        var first = ReadAsync(slots, clock, clock.Elapsed, budget, token => Task.Delay(Timeout.Infinite, token), active.Token);
        var next = ReadAsync(slots, clock, clock.Elapsed, budget,
            _ => throw new AssertFailedException("排队取消后仍发起查询"), waiting.Token);
        await waiting.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => next);
        Assert.AreEqual(0, slots.CurrentCount);
        await active.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => first);
        Assert.AreEqual(1, slots.CurrentCount);
        var retry = await ReadAsync(slots, clock, clock.Elapsed, budget, _ => Task.CompletedTask, CancellationToken.None);
        Assert.AreEqual(Outcome.Success, retry.Result);
    }

    /// <summary>模拟查询占满剩余时间，检验迟到结果及真实异常不会混入成功或被掩盖。</summary>
    [TestMethod]
    public async Task DeadlineAndFailureHaveSeparateOutcomes()
    {
        using var slots = new SemaphoreSlim(1, 1);
        var clock = Stopwatch.StartNew();
        var budget = TimeSpan.FromMilliseconds(100);
        var stalled = await ReadAsync(slots, clock, clock.Elapsed, budget,
            token => Task.Delay(Timeout.Infinite, token), CancellationToken.None);
        Assert.AreEqual(Outcome.CanceledInFlight, stalled.Result);
        var late = await ReadAsync(slots, clock, clock.Elapsed, budget,
            _ => Task.Delay(budget * 2, CancellationToken.None), CancellationToken.None);
        Assert.AreEqual(Outcome.LateResponse, late.Result);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ReadAsync(slots, clock, clock.Elapsed,
            TimeSpan.FromSeconds(15), _ => throw new InvalidDataException(), CancellationToken.None));
        Assert.AreEqual(1, slots.CurrentCount);
    }
}
