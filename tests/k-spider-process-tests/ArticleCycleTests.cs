using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Process.Tests;

/// <summary>用可控批次验证执行顺序与异常归属，数据库提交效果另由 Live 测试核对。</summary>
[TestClass]
public sealed class ArticleCycleTests
{
    private static readonly string[] ReplayOnly = ["重放"];
    private static readonly string[] CompleteCycle = ["重放", "增量"];

    /// <summary>重放尚未结束时增量不能抢先启动。故障汇报不得通过重跑任一批次取得结果。</summary>
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public async Task EachBatchRunsOnceInOrder(bool failReplay, bool failIncremental)
    {
        var first = new KDbException(new TimeoutException("重放连接参数"));
        var second = new KDbException(new IOException("增量原文"));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<string>();
        async Task ReplayAsync(CancellationToken ct)
        {
            calls.Add("重放");
            await release.Task.WaitAsync(ct);
            if (failReplay)
            {
                throw first;
            }
        }
        Task IncrementalAsync(CancellationToken ct)
        {
            calls.Add("增量");
            return failIncremental ? Task.FromException(second) : Task.CompletedTask;
        }

        var cycle = ArticleCycle.RunAsync(ReplayAsync, IncrementalAsync, default);
        CollectionAssert.AreEqual(ReplayOnly, calls);
        release.SetResult();
        if (failReplay || failIncremental)
        {
            var error = await Assert.ThrowsExactlyAsync<KDbException>(() => cycle);
            if (failReplay && failIncremental)
            {
                Assert.AreSame(first, error.InnerException);
                Assert.AreSame(second, error.IncrementalFailure);
                Assert.AreEqual("本轮重放存储失败（TimeoutException）。本轮增量存储失败（IOException）", ArticleCycle.Describe(error));
            }
            else
            {
                Assert.AreSame(failReplay ? first : second, error);
                Assert.IsNull(error.IncrementalFailure);
            }
            Assert.DoesNotContain("连接参数", ArticleCycle.Describe(error));
            Assert.DoesNotContain("原文", ArticleCycle.Describe(error));
        }
        else
        {
            await cycle;
        }
        CollectionAssert.AreEqual(CompleteCycle, calls);
    }

    /// <summary>重放刚释放事务时收到停机请求，即便需要报告重放故障，也不得再打开增量连接。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StopBetweenBatchesPreventsIncremental(bool failed)
    {
        using var stop = new CancellationTokenSource();
        var calls = 0;
        Task ReplayAsync(CancellationToken ct)
        {
            Assert.AreEqual(stop.Token, ct);
            stop.Cancel();
            return failed ? Task.FromException(new KDbException(new TimeoutException())) : Task.CompletedTask;
        }
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => ArticleCycle.RunAsync(
            ReplayAsync, _ => { calls++; return Task.CompletedTask; }, stop.Token));
        Assert.AreEqual(stop.Token, error.CancellationToken);
        Assert.AreEqual(0, calls);
    }

    /// <summary>非存储异常不属于可继续的重放故障，必须立即退出。</summary>
    [TestMethod]
    public async Task UnknownReplayFailureStopsCycle()
    {
        var cause = new InvalidOperationException("解析器不可用");
        var error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => ArticleCycle.RunAsync(
            _ => throw cause, _ => throw new AssertFailedException("不得执行增量"), default));
        Assert.AreSame(cause, error);
    }
}
