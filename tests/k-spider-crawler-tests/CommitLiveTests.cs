using KSpider.Crawler.Adapter;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>只断开触发器所在的测试写连接。事务无法确认回滚时，不应记入失败页或把许可当成普通竞争。</summary>
    [TestMethod]
    [DataRow("sys_task")]
    [DataRow("sys_host_cooldown")]
    [DataRow("crawler_adapter")]
    public async Task RollbackKeepsCrawlerDisconnect(string table)
    {
        var task = await DispatchAsync("skip", "running");
        await ExecuteAsync($"""
            CREATE FUNCTION disconnect_writer() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_terminate_backend(pg_backend_pid()); RETURN NEW; END $$;
            CREATE TRIGGER disconnect BEFORE INSERT OR UPDATE ON {table} FOR EACH ROW EXECUTE FUNCTION disconnect_writer()
            """);
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => table switch
        {
            "sys_task" => _store.RecordFailedPageAsync(task, 1, _ct),
            "sys_host_cooldown" => _store.AcquireHostAsync("example.org", _ct),
            _ => new PostgresAdapterCatalog(_connectionString).SynchronizeAsync(
                [new AdapterMetadata("test.list", "source", "测试", "test", null)], _ct),
        });
        Assert.AreEqual(PostgresErrorCodes.AdminShutdown, (error.GetBaseException() as PostgresException)?.SqlState);
        Assert.IsInstanceOfType<RollbackFailureException>(error.InnerException);
        Assert.IsFalse(error.RolledBack);
        Assert.IsFalse(await ScalarAsync<bool>("SELECT extra ? 'failed_page' FROM sys_task"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_host_cooldown"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM crawler_adapter"));
    }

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
