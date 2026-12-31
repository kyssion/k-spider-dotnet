using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>管理端 Live 必须显式选库。只有宿主测试拥有临时 schema，仓储测试不得清空外部夹具。</summary>
internal static class LiveDatabase
{
    /// <summary>默认门禁按分类排除 Live，显式执行却缺少配置时必须报告失败。</summary>
    internal static string RequireConnectionString()
    {
        var source = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_DB");
        if (string.IsNullOrWhiteSpace(source))
        {
            Assert.Fail("管理端 Live 缺少 K_SPIDER_LIVE_DB，请指定独立的 PostgreSQL 测试库。");
        }

        return source;
    }

    /// <summary>逐例隔离 HTTP 和 gRPC 宿主。回调结束时应已释放宿主和客户端，清理不复用可能已取消的连接。</summary>
    internal static async Task WithSchemaAsync(Func<string, NpgsqlConnection, CancellationToken, Task> run)
    {
        var source = RequireConnectionString();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var scripts = new List<string>();
        foreach (var file in new[] { "001_business_tables.sql", "002_sys_tables.sql" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", file);
            Assert.IsTrue(File.Exists(path), $"管理端 Live 缺少建表夹具 {path}，请重新构建测试项目。");
            scripts.Add(await File.ReadAllTextAsync(path, ct));
        }

        // 标识符只由本地生成。禁止从外部连接串读取待删除的 schema 名。
        var schema = $"admin_live_{Guid.NewGuid():N}";
        var db = new NpgsqlConnectionStringBuilder(source) { SearchPath = schema, Pooling = false };
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(ct);
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection);
        await create.ExecuteNonQueryAsync(ct);
        try
        {
            foreach (var sql in scripts)
            {
                await using var ddl = new NpgsqlCommand(sql, connection);
                await ddl.ExecuteNonQueryAsync(ct);
            }
            await run(db.ConnectionString, connection, ct);
        }
        finally
        {
            // 先释放场景可能持有的事务锁，避免清理连接等待本例未提交的事务。
            await connection.CloseAsync();
            await using var cleanup = new NpgsqlConnection(db.ConnectionString);
            await cleanup.OpenAsync(CancellationToken.None);
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", cleanup);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
