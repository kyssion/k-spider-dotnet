using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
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
