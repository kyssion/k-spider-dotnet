using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using LinqToDB.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>只给本例写连接设置事务空闲期限。先收到除零拒写，再等该连接退出，确保回滚时才发现失联。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task RollbackKeepsOriginalRejection(bool disconnect) => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var probe = new TransactionProbe(services.GetRequiredService<IAdminDbConnectionFactory>());
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => probe.RunAsync(async writer =>
        {
            await writer.ExecuteAsync("INSERT INTO channel_category(name,path) VALUES ('测试','test')", ct);
            var pid = await writer.ExecuteAsync<int>("SELECT pg_backend_pid()", ct);
            try
            {
                return await writer.ExecuteAsync<int>("SELECT 1/0", ct);
            }
            catch (PostgresException) when (disconnect)
            {
                await using var active = new NpgsqlCommand("SELECT EXISTS(SELECT FROM pg_stat_activity WHERE pid=@pid)", db);
                active.Parameters.AddWithValue("pid", pid);
                while ((bool)(await active.ExecuteScalarAsync(ct))!)
                {
                    await Task.Delay(20, ct);
                }
                throw;
            }
        }, disconnect, ct));
        Assert.AreEqual(PostgresErrorCodes.DivisionByZero, (error.GetBaseException() as PostgresException)?.SqlState);
        Assert.AreEqual(disconnect, error.IsUnavailable);
        Assert.AreEqual(disconnect, error.MayHaveCommitted);
        if (disconnect)
        {
            var failure = Assert.IsInstanceOfType<RollbackFailureException>(error.InnerException);
            Assert.AreNotSame(failure.InnerException, failure.RollbackError);
            StringAssert.Contains(error.ToString(), "回滚未确认");
        }
        await using var count = new NpgsqlCommand("SELECT count(*) FROM channel_category", db);
        Assert.AreEqual(0L, await count.ExecuteScalarAsync(ct));
    });

    /// <summary>通过生产仓储的连接和异常边界注入事务体，不在生产代码中暴露故障开关。</summary>
    private sealed class TransactionProbe(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
    {
        internal Task<int> RunAsync(Func<DataConnection, Task<int>> write, bool disconnect, CancellationToken ct) =>
            ExecuteAsync(async db =>
            {
                // 事务体拒写会撤销 SET LOCAL，因此在开启事务前设置本测试的独立会话。
                if (disconnect)
                {
                    await db.ExecuteAsync("SET idle_in_transaction_session_timeout='200ms'", ct);
                }
                return await InTransactionAsync(db, write, ct);
            }, ct);
    }

    /// <summary>事务体内请求取消，回滚仍须在独立令牌下完成，调用方拿到原始取消信号。</summary>
    [TestMethod]
    public Task CancellationInTransactionStillRollsBack() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var probe = new TransactionProbe(services.GetRequiredService<IAdminDbConnectionFactory>());
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => probe.RunAsync(async writer =>
        {
            await writer.ExecuteAsync("INSERT INTO channel_category(name,path) VALUES ('取消','test')", request.Token);
            await request.CancelAsync();
            request.Token.ThrowIfCancellationRequested();
            return 1;
        }, false, request.Token));
        Assert.AreEqual(request.Token, error.CancellationToken);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM channel_category", db);
        Assert.AreEqual(0L, await count.ExecuteScalarAsync(ct));
    });

    /// <summary>仅在延迟触发器执行时断开当前写连接，提交阶段的故障不能误记成显式回滚失败。</summary>
    [TestMethod]
    public Task CommitDisconnectKeepsDriverError() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            CREATE FUNCTION disconnect_writer() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN PERFORM pg_terminate_backend(pg_backend_pid()); RETURN NEW; END $$;
            CREATE CONSTRAINT TRIGGER disconnect AFTER INSERT ON channel_category
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION disconnect_writer()
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<IChannelRepository>();
        var input = new CategoryInput(null, "测试", 1, "active");
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() => store.SaveCategoryAsync(null, input, ct));
        Assert.AreEqual(PostgresErrorCodes.AdminShutdown, (error.InnerException as PostgresException)?.SqlState);
        Assert.IsTrue(error.IsUnavailable);
        Assert.IsTrue(error.MayHaveCommitted);
        sql.CommandText = "SELECT count(*) FROM channel_category";
        Assert.AreEqual(0L, await sql.ExecuteScalarAsync(ct));
    });

    /// <summary>在事务提交时才拒绝建单或放弃。已知拒写不能误判为失联，且任务与调度进度必须一起回退。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task DeferredTaskRejectionPreservesCause(bool abandon) => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','s','d');
            CREATE FUNCTION reject_task() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE EXCEPTION '拒绝任务提交'; END $$;
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<ITaskRepository>();
        var input = new SysTaskInsert(Guid.NewGuid(), "channel_round", """{"channel_id":1}""", "pushing", "{}", 1);
        var original = abandon ? await store.InsertAsync(input, ct) : null;
        sql.CommandText = """
            CREATE CONSTRAINT TRIGGER delayed AFTER INSERT OR UPDATE ON sys_task
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION reject_task()
            """;
        await sql.ExecuteNonQueryAsync(ct);

        var error = original is null
            ? await Assert.ThrowsExactlyAsync<KDbException>(() => store.InsertAsync(input, ct))
            : await Assert.ThrowsExactlyAsync<KDbException>(() => store.TryAbandonAsync(original, "测试放弃", ct));
        Assert.AreEqual("P0001", (error.InnerException as PostgresException)?.SqlState);
        Assert.IsFalse(error.MayHaveCommitted);
        var state = await store.RecoverRoundAsync(1, ct);
        Assert.AreEqual(original?.Id, state.ActiveId);
        Assert.AreEqual(original?.CreateTime, state.LastRunAt);
        sql.CommandText = "DROP TRIGGER delayed ON sys_task";
        await sql.ExecuteNonQueryAsync(ct);
        var task = original ?? await store.InsertAsync(input, ct);
        Assert.IsTrue(await store.TryAbandonAsync(task, "测试放弃", ct));
    });

    /// <summary>配置唯一性约束可在提交才生效，仍须走现有冲突分支，不能吞掉原始 SQLSTATE。</summary>
    [TestMethod]
    public Task DeferredConfigurationRejectionKeepsConflict() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            ALTER TABLE channel_category DROP CONSTRAINT channel_category_path_key;
            ALTER TABLE channel_category ADD UNIQUE(path) DEFERRABLE INITIALLY DEFERRED;
            INSERT INTO channel_category(name,path) VALUES ('原分类','原分类')
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        var channels = services.GetRequiredService<IChannelRepository>();
        var input = new CategoryInput(null, "原分类", 1, "active");
        Assert.AreEqual(WriteStatus.Conflict, (await channels.SaveCategoryAsync(null, input, ct)).Status);
        sql.CommandText = "SELECT count(*) FROM channel_category";
        Assert.AreEqual(1L, await sql.ExecuteScalarAsync(ct));
        Assert.AreEqual(WriteStatus.Applied, (await channels.SaveCategoryAsync(null, input with { Name = "新分类" }, ct)).Status);
    });
}
