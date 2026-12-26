using System.Diagnostics;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>只在容量脚本刚创建的套接字实例上维护、备份并另库还原。普通联调不能启用。</summary>
    private async Task MeasureStorageAsync(Load load, string socket)
    {
        var options = new NpgsqlConnectionStringBuilder(_connectionString);
        Assert.IsTrue(socket.StartsWith("/tmp/k-spider-capacity.", StringComparison.Ordinal) &&
            options.Host == socket && options.Port == 5432 && options.Database == "postgres" && options.Username == "load_test");
        await using var guard = new NpgsqlCommand("""
            SELECT inet_server_addr() IS NULL AND current_setting('listen_addresses')=''
                AND current_setting('unix_socket_directories')=@socket AND current_setting('k_spider.storage_socket',true)=@socket
                AND current_database()='postgres' AND current_user='load_test' AND current_schema()=@schema
            """, _db);
        guard.Parameters.AddWithValue("socket", socket);
        guard.Parameters.AddWithValue("schema", _schema);
        Assert.IsTrue(await guard.ExecuteScalarAsync(_ct) is true, "存储测量只允许私有实例");
        async Task<long> RunAsync(string tool, params string[] args)
        {
            var start = new ProcessStartInfo(tool) { UseShellExecute = false, WorkingDirectory = socket };
            // 不继承外部服务名、PGHOSTADDR 或密码文件，所有工具都只访问本次套接字。
            start.Environment.Clear();
            start.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH");
            start.Environment["HOME"] = socket;
            foreach (var arg in new[] { "-h", socket, "-p", "5432", "-U", "load_test", "-w" }.Concat(args))
            {
                start.ArgumentList.Add(arg);
            }
            var time = Stopwatch.StartNew();
            using var child = Process.Start(start)!;
            await child.WaitForExitAsync(_ct);
            Assert.AreEqual(0, child.ExitCode, tool);
            return time.ElapsedMilliseconds;
        }

        // 按主键排序后逐行核对，长正文与原稿不落日志、不把整库载入内存。
        var rows = load.Rows + load.Rate * load.Duration;
        var wal = await WalAsync();
        var time = Stopwatch.StartNew();
        await ExecuteAsync("VACUUM (ANALYZE) data_source, data_detail, processed_article");
        var maintenance = time.ElapsedMilliseconds;
        var maintenanceWal = await WalAsync() - wal;
        var sizes = new List<long>();
        string[] tables = ["data_source", "data_detail", "processed_article"];
        foreach (var table in tables)
        {
            sizes.Add(await ScalarAsync<long>($"SELECT pg_total_relation_size('{table}')"));
        }
        var dump = await RunAsync("pg_dump", "-Fc", "-n", _schema, "-f", "sample.dump", "postgres");
        var create = await RunAsync("createdb", "recovered");
        var restore = await RunAsync("pg_restore", "-e", "-d", "recovered", "sample.dump");
        options.Database = "recovered";
        await using var recovered = new NpgsqlConnection(options.ConnectionString);
        await recovered.OpenAsync(_ct);
        time.Restart();
        foreach (var table in tables)
        {
            var sql = $"SELECT sha256(convert_to(to_jsonb(t)::text,'UTF8')) FROM {table} t ORDER BY id";
            await using var original = new NpgsqlCommand(sql, _db);
            await using var copy = new NpgsqlCommand(sql, recovered);
            await using var left = await original.ExecuteReaderAsync(_ct);
            await using var right = await copy.ExecuteReaderAsync(_ct);
            for (var i = 0; i < rows; i++)
            {
                Assert.IsTrue(await left.ReadAsync(_ct) && await right.ReadAsync(_ct), table);
                CollectionAssert.AreEqual(left.GetFieldValue<byte[]>(0), right.GetFieldValue<byte[]>(0), table);
            }
            Assert.IsFalse(await left.ReadAsync(_ct));
            Assert.IsFalse(await right.ReadAsync(_ct));
        }
        Console.WriteLine("存储恢复对账完成 " + JsonSerializer.Serialize(new
        {
            load.Sample,
            Rows = rows,
            SourceBytes = sizes[0],
            DetailBytes = sizes[1],
            ArticleBytes = sizes[2],
            VacuumMs = maintenance,
            VacuumWal = maintenanceWal,
            DumpMs = dump,
            DumpBytes = new FileInfo(Path.Combine(socket, "sample.dump")).Length,
            CreateMs = create,
            RestoreMs = restore,
            CompareMs = time.ElapsedMilliseconds,
        }));
    }
}
