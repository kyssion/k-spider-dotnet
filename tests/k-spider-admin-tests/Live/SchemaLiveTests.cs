using KSpider.Admin.Repository.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>即使数据库能连接且唯一键齐全，也要在缺失心跳列时阻止服务启动。</summary>
    [TestMethod]
    public Task MissingJobColumnFailsBeforeServing() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var store = services.GetRequiredService<PostgresSchemaCheck>();
        await store.CheckSchemaAsync(ct);
        await using var change = new NpgsqlCommand("ALTER TABLE sys_article_job DROP COLUMN pending_count", db);
        await change.ExecuteNonQueryAsync(ct);
        var failure = await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => store.CheckSchemaAsync(ct));
        Assert.IsInstanceOfType<SchemaMismatchException>(failure.InnerException);
        StringAssert.Contains(failure.InnerException!.Message, "sys_article_job.pending_count");
    });

    /// <summary>节点上线与原文查询依赖的列不在探活查询内，启动时应独立阻断结构漂移。</summary>
    [TestMethod]
    [DataRow("ALTER TABLE sys_node RENAME node_type TO obsolete", "sys_node.node_type")]
    [DataRow("ALTER TABLE data_source RENAME data_status TO obsolete", "data_source.data_status")]
    [DataRow("ALTER TABLE data_source RENAME pending_since TO obsolete", "data_source.pending_since")]
    [DataRow("ALTER TABLE data_source RENAME retry_queued_at TO obsolete", "data_source.retry_queued_at")]
    [DataRow("ALTER TABLE processed_article DROP COLUMN published_at", "processed_article.published_at")]
    [DataRow("ALTER TABLE data_detail DROP COLUMN data_status", "data_detail.data_status")]
    [DataRow("ALTER TABLE channel_category ALTER COLUMN sort_no TYPE bigint", "channel_category.sort_no")]
    [DataRow("ALTER TABLE crawler_adapter DROP COLUMN parser_code", "crawler_adapter.parser_code")]
    [DataRow("ALTER TABLE channel DROP CONSTRAINT channel_uk", "channel")]
    public Task MissingReadOrWriteDependencyRejectsStartup(string sql, string name) =>
        WithConsoleAsync(async (_, db, services, ct) =>
        {
            var store = services.GetRequiredService<PostgresSchemaCheck>();
            await store.CheckSchemaAsync(ct);
            await using var change = new NpgsqlCommand(sql, db);
            await change.ExecuteNonQueryAsync(ct);
            var failure = await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => store.CheckSchemaAsync(ct));
            StringAssert.Contains(failure.InnerException!.Message, name);
        });
}
