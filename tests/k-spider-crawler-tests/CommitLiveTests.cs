using KSpider.Crawler.Adapter;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>故障在提交时触发，不能丢失服务端错误或把许可误判为已被其他节点占用。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DeferredCrawlerRejectionKeepsDatabaseError(bool catalog)
    {
        var table = catalog ? "crawler_adapter" : "sys_host_cooldown";
        await ExecuteAsync($"""
            CREATE FUNCTION reject_commit() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION '拒绝提交'; END $$;
            CREATE CONSTRAINT TRIGGER delayed AFTER INSERT ON {table} DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION reject_commit()
            """);

        async Task WriteAsync()
        {
            if (catalog)
            {
                var store = new PostgresAdapterCatalog(_connectionString);
                await store.SynchronizeAsync([new AdapterMetadata("test.list", "source", "测试", "test", null)], _ct);
                return;
            }
            await _store.AcquireHostAsync("example.org", _ct);
        }

        var error = await Assert.ThrowsExactlyAsync<KDbException>(WriteAsync);
        Assert.AreEqual("P0001", (error.GetBaseException() as PostgresException)?.SqlState);
        Assert.IsFalse(error.RolledBack);
        Assert.AreEqual(0L, await ScalarAsync<long>($"SELECT count(*) FROM {table}"));
        await ExecuteAsync($"DROP TRIGGER delayed ON {table}");
        await WriteAsync();
        Assert.AreEqual(1L, await ScalarAsync<long>($"SELECT count(*) FROM {table}"));
    }
}
