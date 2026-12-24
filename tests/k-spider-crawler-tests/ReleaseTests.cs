using System.Net;
using System.Net.Http.Headers;
using System.Text;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

/// <summary>复用 TestData/README.md 记录的统计局 2026-09-30 两份响应。离线门禁不访问源站。</summary>
[TestClass]
public sealed class ReleaseTests
{
    internal static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", $"stats_policy_{name}.html"));

    internal sealed class ResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private static readonly ChannelRound Round = new(new Dispatch(7, Guid.NewGuid(), "one"),
        new DateTime(2026, 9, 30, 1, 0, 0, DateTimeKind.Utc), 2, 1, "stats.zxfb.list", "stats.zxfb.detail", "skip");

    [TestMethod]
    public void RegistryResolvesMatchedReleaseAndPreservesExactItem()
    {
        var registry = AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly);
        var bindings = new ChannelBindings(registry);
        var (list, parser) = bindings.List(Round);
        var (detail, validator) = bindings.Detail(Round.Detail);
        Assert.AreEqual("https://www.stats.gov.cn/sj/zxfb/", list.Address.AbsoluteUri);
        var html = Fixture("list");
        var rows = parser.ReadList(html);
        Assert.HasCount(15, rows);
        Assert.AreEqual(rows.Count, rows.Select(row => row.Address).Distinct().Count());
        var first = rows[0];
        Assert.AreEqual("https://www.stats.gov.cn/sj/zxfb/202609/t20260930_1965449.html", first.Address.AbsoluteUri);
        Assert.AreEqual(first.Address, detail.GetAddress(first.Raw));
        var original = Encoding.UTF8.GetString(html);
        var begin = original.IndexOf("<li>", original.IndexOf("list-content", StringComparison.Ordinal), StringComparison.Ordinal);
        var end = original.IndexOf("</li>", begin, StringComparison.Ordinal) + 5;
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes(original[begin..end]), first.Raw);
        validator.ValidateDetail(Fixture("detail"));
        Assert.ThrowsExactly<InvalidDataException>(() => validator.ValidateDetail(html));
        Assert.ThrowsExactly<InvalidDataException>(() => parser.ReadList(Fixture("detail")));
        Assert.ThrowsExactly<InvalidOperationException>(() => bindings.List(Round with { Detail = Round.Source }));
    }

    [TestMethod]
    public void NormalizesDisplayLinksAndRejectsForeignOrMalformedTargets()
    {
        var first = new ReleaseParser().ReadList(Fixture("list"))[0];
        var item = Encoding.UTF8.GetString(first.Raw);
        var link = "." + first.Address.AbsolutePath["/sj/zxfb".Length..];
        byte[] Replace(string value) => Encoding.UTF8.GetBytes(item.Replace(link, value, StringComparison.Ordinal));
        Assert.AreEqual(first.Address, ReleaseParser.ResolveItem(Replace(first.Address.AbsoluteUri + "?view=1#top")));
        Assert.ThrowsExactly<InvalidDataException>(() => ReleaseParser.ResolveItem(Replace("https://example.org" + first.Address.AbsolutePath)));
        Assert.ThrowsExactly<InvalidDataException>(() => ReleaseParser.ResolveItem(Replace("../index.html")));
        Assert.ThrowsExactly<InvalidDataException>(() => ReleaseParser.ResolveItem([255]));
    }

    [TestMethod]
    public void OnlyAppendDistinguishesTaskWindowsAndIgnoresRedelivery()
    {
        var address = new ReleaseParser().ReadList(Fixture("list"))[0].Address;
        string Key(ChannelRound round) => round.Key("stats.zxfb", address);
        Assert.StartsWith("stats.zxfb:2:", Key(Round));
        Assert.AreNotEqual(Key(Round), Key(Round with { ChannelId = 3 }));
        Assert.AreEqual(Key(Round), Key(Round with { Mode = "overwrite", Created = Round.Created.AddDays(1) }));
        var append = Round with { Mode = "append" };
        Assert.AreNotEqual(Key(append), Key(Round));
        Assert.AreEqual(Key(append), Key(append with { Dispatch = new Dispatch(7, Guid.NewGuid(), "two") }));
        Assert.AreNotEqual(Key(append), Key(append with { Dispatch = append.Dispatch with { Id = 8 } }));
        Assert.AreNotEqual(Key(append), Key(append with { Created = append.Created.AddDays(1) }));
    }

    [TestMethod]
    public async Task MappedDnsDenialAndCooldownExplainCauseWithoutExposingRequest()
    {
        var domains = new CrawlDomains();
        var mapped = IPAddress.Parse("198.18.0.10");
        var denied = Assert.ThrowsExactly<HttpRequestException>(() => domains.SelectTargets([mapped]));
        var inner = new HttpRequestException(HttpRequestError.ConnectionError, "https://example.org/?key=sensitive", denied);
        Assert.IsTrue(SourceFailure.WasDeferred(inner));
        var clock = new Clock();
        using var handler = new ResponseHandler(_ => throw inner);
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, clock);
        Task<byte[]> Fetch() => gateway.GetAsync(ReleaseList.Home, default);
        var error = RoundEngine.Describe(await Assert.ThrowsExactlyAsync<HttpRequestException>(Fetch));
        Assert.Contains("Crawler:AllowFakeIp", error);
        Assert.DoesNotContain("sensitive", error);

        foreach (var second in new[] { 10, 55 })
        {
            clock.Now = DateTimeOffset.UnixEpoch.AddSeconds(second);
            var cooldown = RoundEngine.Describe(await Assert.ThrowsExactlyAsync<HttpRequestException>(Fetch));
            Assert.Contains($"剩余约 {60 - second} 秒", cooldown);
            Assert.EndsWith(error, cooldown);
            Assert.AreEqual(1, handler.Calls);
        }
        clock.Now = DateTimeOffset.UnixEpoch.AddSeconds(60);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(Fetch);
        Assert.AreEqual(2, handler.Calls);
    }

    [TestMethod]
    public void OnlyExplicitlyAllowedAddressesReachConnection()
    {
        var normal = new CrawlDomains();
        var proxy = new CrawlDomains(allowFakeIp: true);
        var mapped = IPAddress.Parse("198.19.255.254");
        var direct = IPAddress.Parse("1.1.1.1");
        Assert.AreEqual(direct, normal.SelectTargets([mapped, direct, IPAddress.Loopback]).Single());
        Assert.AreEqual(mapped, proxy.SelectTargets([mapped, IPAddress.Loopback]).Single());
        var denied = Assert.ThrowsExactly<HttpRequestException>(() => proxy.SelectTargets([IPAddress.Loopback]));
        Assert.Contains("公开地址", RoundEngine.Describe(denied));
        Assert.DoesNotContain("AllowFakeIp", RoundEngine.Describe(denied));
    }

    [TestMethod]
    public void NetworkDiagnosticsOnlyExposeSafeReason()
    {
        const string unsafeText = "https://example.org/?key=sensitive";
        foreach (var (kind, reason) in new[]
        {
            (HttpRequestError.NameResolutionError, "DNS"),
            (HttpRequestError.SecureConnectionError, "证书"),
            (HttpRequestError.ConfigurationLimitExceeded, "超出"),
            (HttpRequestError.ConnectionError, "无法连接"),
        })
        {
            var error = RoundEngine.Describe(new HttpRequestException(kind, unsafeText));
            Assert.Contains(reason, error);
            Assert.DoesNotContain("sensitive", error);
        }
        Assert.AreEqual("来源请求超时", RoundEngine.Describe(new HttpRequestException(unsafeText, new TaskCanceledException())));
    }

    /// <summary>先读响应头后仍要限制成功正文，超限内容不得送入解析器。</summary>
    [TestMethod]
    public async Task OversizedSuccessNeverReachesParser()
    {
        using var handler = new ResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[8 * 1024 * 1024 + 1]),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, new Clock());
        var inspected = false;
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() =>
            gateway.GetAsync(ReleaseList.Home, CancellationToken.None, inspect: _ => inspected = true));
        Assert.IsFalse(inspected);
        Assert.AreEqual(1, handler.Calls);
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [TestMethod]
    [DataRow(HttpStatusCode.TooManyRequests)]
    [DataRow(HttpStatusCode.Forbidden)]
    [DataRow(HttpStatusCode.Redirect)]
    [DataRow(HttpStatusCode.ServiceUnavailable)]
    public async Task GatewayHonorsCooldownAndCancellation(HttpStatusCode status)
    {
        var clock = new Clock();
        using var handler = new ResponseHandler(_ => new HttpResponseMessage(status)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(3)) },
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, clock);
        Task<byte[]> Fetch() => gateway.GetAsync(ReleaseList.Home, CancellationToken.None);
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(Fetch);
        Assert.AreEqual(status, error.StatusCode);
        Assert.AreEqual($"来源响应 HTTP {(int)status}", RoundEngine.Describe(error));
        clock.Now = clock.Now.AddMinutes(2);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(Fetch);
        Assert.AreEqual(1, handler.Calls);
        clock.Now = clock.Now.AddMinutes(1);
        await Assert.ThrowsAsync<OperationCanceledException>(() => gateway.GetAsync(ReleaseList.Home, new CancellationToken(true)));
        Assert.AreEqual(1, handler.Calls);
        await Assert.ThrowsExactlyAsync<HttpRequestException>(Fetch);
        Assert.AreEqual(2, handler.Calls);
    }
}
