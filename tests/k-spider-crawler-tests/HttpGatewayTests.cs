using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Kernel;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>离线测试也走轮次入口。只替换许可存储和 HTTP 处理器，核对退出顺序及共享故障分类。</summary>
[TestClass]
public sealed class HttpGatewayTests
{
    private static readonly string[] ExpectedSteps = ["占用", "复核", "发送", "归还"];

    /// <summary>同一个取消异常，轮次取消不发布故障，请求自身超时才通知其他节点等待。</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RoundCancellationAndRequestTimeoutReleaseTheSamePermit(bool cancelRound)
    {
        var dispatch = new Dispatch(7, Guid.NewGuid(), "initial");
        var permits = new RecordingPermits();
        using var round = new CancellationTokenSource();
        using var handler = new ReleaseTests.ResponseHandler(_ =>
        {
            permits.Steps.Add("发送");
            if (cancelRound)
            {
                round.Cancel();
            }
            throw new OperationCanceledException("模拟请求中止");
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        Task<byte[]> Fetch() => gateway.GetAsync(ReleaseList.Home, permits, dispatch, round.Token);
        if (cancelRound)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(Fetch);
            Assert.IsNull(permits.Error);
        }
        else
        {
            var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(Fetch);
            Assert.AreEqual("来源请求超时", SourceFailure.Describe(failure));
            Assert.AreEqual("来源请求超时", permits.Error);
        }
        Assert.AreEqual(dispatch, permits.Owner);
        CollectionAssert.AreEqual(ExpectedSteps, permits.Steps);
    }

    private sealed class RecordingPermits : IHostPermits
    {
        private readonly Guid _token = Guid.NewGuid();
        internal List<string> Steps { get; } = [];
        internal Dispatch? Owner { get; private set; }
        internal string? Error { get; private set; }

        /// <summary>独立生成许可令牌，归还时核对原主机和原令牌。</summary>
        public Task<Guid> AcquireHostAsync(string host, CancellationToken ct)
        {
            Assert.AreEqual(ReleaseList.Home.Host, host);
            Steps.Add("占用");
            return Task.FromResult(_token);
        }

        /// <summary>记录实际传入的身份，避免仅检查调用次数。</summary>
        public Task CheckOwnerAsync(Dispatch task, CancellationToken ct)
        {
            Steps.Add("复核");
            Owner = task;
            return Task.CompletedTask;
        }

        /// <summary>响应头尚未到达时，不应凭空生成来源指定的重试期限。</summary>
        public Task ReleaseHostAsync(string host, Guid token, string? error, TimeSpan? delay, DateTimeOffset? date)
        {
            Assert.AreEqual(ReleaseList.Home.Host, host);
            Assert.AreEqual(_token, token);
            Assert.IsNull(delay);
            Assert.IsNull(date);
            Steps.Add("归还");
            Error = error;
            return Task.CompletedTask;
        }
    }
}
