using Grpc.Core;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Scheduler;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Crawler.Tests;

[TestClass]
public sealed class AdapterRegistryTests
{
    [CrawlerParser("test.parser")]
    private sealed class Parser : ICrawlerParser;

    [CrawlerAdapter(Code = "feed", Name = "列表", Type = AdapterType.Source, ParserCode = "test.parser",
        Description = "列表用途", ParameterHelp = "可选栏目")]
    private sealed class Feed : ISourceAdapter;

    [CrawlerAdapter(Code = "article", Name = "正文", Type = AdapterType.Detail, ParserCode = "test.parser")]
    private sealed class Article : IDetailAdapter;

    [TestMethod]
    public void DiscoversConcreteImplementationsAndResolvesParser()
    {
        var registry = AdapterRegistry.Create([typeof(Feed), typeof(Article), typeof(Parser)]);
        Assert.AreEqual("article", registry.Entries[0].Code);
        Assert.AreEqual("detail", registry.Entries[0].Type);
        var feed = registry.Resolve("feed");
        Assert.AreEqual(typeof(Feed), feed.Implementation);
        Assert.AreEqual(typeof(Parser), feed.Parser);
        Assert.AreEqual("列表用途\n\n参数说明\n可选栏目", feed.Metadata.Description);
        Assert.ThrowsExactly<InvalidOperationException>(() => registry.Resolve("Feed"));
    }

    [CrawlerAdapter(Code = "feed", Name = "重复", Type = AdapterType.Detail, ParserCode = "test.parser")]
    private sealed class Duplicate : IDetailAdapter;

    [CrawlerAdapter(Code = "x", Name = "冲突", Type = AdapterType.Source, ParserCode = "test.parser")]
    private sealed class WrongRole : IDetailAdapter;

    [CrawlerAdapter(Code = " ", Name = "缺少编码", Type = AdapterType.Source, ParserCode = "test.parser")]
    private sealed class NoCode : ISourceAdapter;

    private sealed class MissingDeclaration : ISourceAdapter;

    [TestMethod]
    public void RejectsBrokenAssembliesBeforePublishingAnything()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => AdapterRegistry.Discover(typeof(Feed).Assembly));
        Assert.ThrowsExactly<InvalidOperationException>(() => AdapterRegistry.Create([typeof(Feed)]));
        Assert.ThrowsExactly<InvalidOperationException>(() => AdapterRegistry.Create([typeof(Parser), typeof(Parser)]));
        foreach (var type in new[] { typeof(Duplicate), typeof(WrongRole), typeof(NoCode), typeof(MissingDeclaration) })
        {
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                AdapterRegistry.Create([typeof(Parser), typeof(Feed), type]));
        }
    }

    [TestMethod]
    public async Task StartupSynchronizesVerifiedEntriesAndDoesNotMaskErrors()
    {
        var registry = AdapterRegistry.Create([typeof(Feed), typeof(Parser)]);
        var catalog = new RecordingCatalog();
        var startup = new AdapterStartup(registry, catalog, NullLogger<AdapterStartup>.Instance);
        await startup.StartAsync(CancellationToken.None);
        Assert.AreSame(registry.Entries, catalog.Received);
        catalog.Fail = true;
        await Assert.ThrowsExactlyAsync<KDbException>(() => startup.StartAsync(CancellationToken.None));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            new PostgresAdapterCatalog(null).SynchronizeAsync(registry.Entries, CancellationToken.None));
    }

    [TestMethod]
    public async Task EmptyBuildReportsExplicitEmptyAndDoesNotWrite()
    {
        var registry = AdapterRegistry.Create([]);
        var catalog = new RecordingCatalog { Fail = true };
        await new AdapterStartup(registry, catalog, NullLogger<AdapterStartup>.Instance).StartAsync(CancellationToken.None);
        Assert.IsNull(catalog.Received);
        var capabilities = new CrawlerRegistration(registry).CreateMessage().Register.AdapterCapabilities;
        Assert.IsNotNull(capabilities);
        Assert.IsEmpty(capabilities.Codes);
    }

    [TestMethod]
    public async Task ConnectSendsFreshCapabilitiesAndRequiresMatchingAcknowledgement()
    {
        var registry = AdapterRegistry.Create([typeof(Article), typeof(Parser)]);
        var registration = new CrawlerRegistration(registry);
        var client = new RegistrationClient(registration.NodeId);
        using (await registration.ConnectAsync(client, "{}", CancellationToken.None))
        {
            Assert.IsNotNull(client.Sent);
            Assert.AreEqual("crawler", client.Sent.Register.NodeType);
            Assert.AreEqual(registration.NodeId.ToString("D"), client.Sent.Register.NodeId);
            Assert.AreEqual("article", client.Sent.Register.AdapterCapabilities.Codes.Single());
            client.Sent.Register.AdapterCapabilities.Codes.Clear();
            Assert.AreEqual("article", registration.CreateMessage().Register.AdapterCapabilities.Codes.Single());
            Assert.IsFalse(client.Disposed);
        }
        Assert.IsTrue(client.Disposed);

        var mismatch = new RegistrationClient(Guid.NewGuid());
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            registration.ConnectAsync(mismatch, null, CancellationToken.None));
        Assert.IsTrue(mismatch.Disposed);
    }

    private sealed class RecordingCatalog : IAdapterCatalog
    {
        public IReadOnlyList<AdapterMetadata>? Received { get; private set; }
        public bool Fail { get; set; }

        public Task<int> SynchronizeAsync(IReadOnlyList<AdapterMetadata> entries, CancellationToken cancellationToken)
        {
            Received = entries;
            return Fail ? throw new KDbException("模拟目录故障", new IOException()) : Task.FromResult(entries.Count);
        }
    }

    /// <summary>仅替换双向流的传输层，使用契约项目生成的客户端和消息。</summary>
    private sealed class RegistrationClient(Guid ack) : Scheduler.SchedulerClient,
        IClientStreamWriter<NodeMessage>, IAsyncStreamReader<AdminMessage>
    {
        public bool Disposed { get; private set; }
        public NodeMessage? Sent { get; private set; }
        public WriteOptions? WriteOptions { get; set; }
        public AdminMessage Current => new() { RegisterAck = new RegisterAck { NodeId = ack.ToString("D") } };

        public override AsyncDuplexStreamingCall<NodeMessage, AdminMessage> Connect(CallOptions options) =>
            new(this, this, Task.FromResult(new Metadata()), () => Status.DefaultSuccess,
                () => new Metadata(), () => Disposed = true);

        public Task WriteAsync(NodeMessage message)
        {
            Sent = message;
            return Task.CompletedTask;
        }

        public Task CompleteAsync() => Task.CompletedTask;

        public Task<bool> MoveNext(CancellationToken cancellationToken) => Task.FromResult(Sent is not null);
    }
}
