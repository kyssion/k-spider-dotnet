using System.Net.Http.Json;
using System.Text.Json;
using KSpider.Admin.Api.Contracts;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    private static readonly string[] FilteredLists = ["/api/tasks?status=success", "/api/article-jobs/history?kind=replay&status=queued"];

    /// <summary>两种分页都在有筛选的深页、末页、越界和零匹配时保留准确总数及顺序。</summary>
    [TestMethod]
    public Task ManagementPagesKeepFilteredIdsAtDepth() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status)
            SELECT gen_random_uuid(),'channel_round','{}',CASE WHEN n%2=1 THEN 'success' ELSE 'cancelled' END
            FROM generate_series(1,4002) n ORDER BY n;
            INSERT INTO sys_article_job(kind,status,from_id,to_id)
            SELECT 'replay',CASE WHEN n%2=1 THEN 'queued' ELSE 'completed' END,n,n
            FROM generate_series(1,4002) n ORDER BY n;
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        foreach (var path in FilteredLists)
        {
            Assert.AreEqual("2001/4001,3999", await ReadPageIdsAsync(client, path, 1, 2, ct));
            Assert.AreEqual("2001/5,3", await ReadPageIdsAsync(client, path, 1000, 2, ct));
            Assert.AreEqual("2001/1", await ReadPageIdsAsync(client, path, 1001, 2, ct));
            Assert.AreEqual("2001/", await ReadPageIdsAsync(client, path, 1002, 2, ct));
        }
        Assert.AreEqual("0/", await ReadPageIdsAsync(client, "/api/tasks?status=running", 1, 2, ct));
        Assert.AreEqual("0/", await ReadPageIdsAsync(client, "/api/article-jobs/history?status=paused", 1, 2, ct));
    });

    /// <summary>资源和详情都有同名的创建时间与编号。较大的编号可以更早创建，同一时间才按编号倒序。</summary>
    [TestMethod]
    [DataRow("/api/raw-data/sources?channelId=1")]
    [DataRow("/api/raw-data/sources/1/details")]
    public Task RawPagesUseRowTimeAndBreakTiesWithId(string path) => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('分页','pages');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,create_time)
            SELECT 1,n::text,'s','d','',CASE WHEN n=3 THEN now()-interval '1 day' ELSE now() END
            FROM generate_series(1,3) n ORDER BY n;
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,create_time)
            SELECT 1,1,record_key,'https://example.test/'||record_key,'d','',create_time FROM data_source ORDER BY id;
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        Assert.AreEqual("3/2,1", await ReadPageIdsAsync(client, path, 1, 2, ct));
        Assert.AreEqual("3/3", await ReadPageIdsAsync(client, path, 2, 2, ct));
        Assert.AreEqual("3/", await ReadPageIdsAsync(client, path, 3, 2, ct));
    });

    /// <summary>仅在隔离 schema 中替换读取入口。等第一条语句取得快照并阻塞后提交写入，下一次请求才应看到变化。</summary>
    [TestMethod]
    [DataRow("sys_task", true)]
    [DataRow("sys_task", false)]
    [DataRow("sys_article_job", true)]
    [DataRow("sys_article_job", false)]
    [DataRow("processed_article", true)]
    [DataRow("processed_article", false)]
    public Task PageKeepsCountAndRowsInOneSnapshot(string table, bool insert) =>
        WithConsoleAsync(async (client, db, _, ct) =>
        {
            var (path, seed) = await PreparePageReadAsync(db, table, ct);
            await using var block = await db.BeginTransactionAsync(ct);
            await using var sql = new NpgsqlCommand("LOCK TABLE page_barrier IN ACCESS EXCLUSIVE MODE", db);
            await sql.ExecuteNonQueryAsync(ct);
            var pending = ReadPageIdsAsync(client, path, 1, 2, ct);
            await WaitForPageReaderAsync(db, pending, ct);
            sql.CommandText = insert ? seed + " FROM generate_series(4,4) n" : "DELETE FROM page_rows WHERE id=3";
            Assert.AreEqual(1, await sql.ExecuteNonQueryAsync(ct));
            await block.CommitAsync(ct);

            Assert.AreEqual("3/3,2", await pending);
            Assert.AreEqual(insert ? "4/4,3" : "2/2,1", await ReadPageIdsAsync(client, path, 1, 2, ct));
            Assert.AreEqual(insert ? "4/2,1" : "2/", await ReadPageIdsAsync(client, path, 2, 2, ct));
            Assert.AreEqual(insert ? "4/" : "2/", await ReadPageIdsAsync(client, path, int.MaxValue, 100, ct));
        });

    /// <summary>视图保留原投影。读取第一行时才触碰屏障表，确保语句在写入提交前已经取得快照。</summary>
    private static async Task<(string Path, string Seed)> PreparePageReadAsync(NpgsqlConnection db, string table, CancellationToken ct)
    {
        // 三种查询按编号倒序。文章使用相同更新时间，作为已有单语句实现的对照。
        var (path, seed) = table switch
        {
            "sys_task" => ("/api/tasks?status=success",
                "INSERT INTO sys_task(node_id,task_type,task_detail,status) SELECT gen_random_uuid(),'channel_round','{}','success'"),
            "sys_article_job" => ("/api/article-jobs/history?kind=replay&status=queued",
                "INSERT INTO sys_article_job(kind,status,from_id,to_id) SELECT 'replay','queued',n,n"),
            "processed_article" => ("/api/articles?status=success",
                """
                INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,update_time)
                SELECT n,now(),'stats.zxfb',2,'https://www.stats.gov.cn/'||n,'标题','正文','success','2026-01-01 00:00+00'
                """),
            _ => throw new ArgumentOutOfRangeException(nameof(table)),
        };
        await using var sql = new NpgsqlCommand($$"""
            INSERT INTO channel_category(name,path) VALUES ('分页','pages');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw) VALUES (1,'a','s','d','');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            SELECT 1,1,n::text,'https://www.stats.gov.cn/'||n,'stats.zxfb.detail','' FROM generate_series(1,4) n;
            ALTER TABLE {{table}} RENAME TO page_rows;
            CREATE TABLE page_barrier(id int);
            CREATE FUNCTION wait_for_page() RETURNS boolean LANGUAGE plpgsql VOLATILE AS $$
            BEGIN
                PERFORM id FROM page_barrier;
                RETURN true;
            END $$;
            CREATE VIEW {{table}} AS SELECT * FROM page_rows WHERE wait_for_page();
            {{seed}} FROM generate_series(1,3) n ORDER BY n;
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        return (path, seed);
    }

    /// <summary>只看本库本例的等待锁。请求若提前结束则直接报告失败，不能靠固定延迟推断并发顺序。</summary>
    private static async Task WaitForPageReaderAsync(NpgsqlConnection db, Task pending, CancellationToken ct)
    {
        await using var sql = new NpgsqlCommand("""
            SELECT EXISTS(SELECT FROM pg_locks WHERE relation='page_barrier'::regclass
                AND database=(SELECT oid FROM pg_database WHERE datname=current_database()) AND NOT granted)
            """, db);
        while (!pending.IsCompleted && await sql.ExecuteScalarAsync(ct) is not true)
        {
            await Task.Delay(10, ct);
        }
        if (pending.IsCompleted)
        {
            await pending;
            Assert.Fail("未观察到分页读取等待");
        }
    }

    /// <summary>同时检查返回的分页元数据和原始编号，空页用斜线后的空串表示。</summary>
    private static async Task<string> ReadPageIdsAsync(HttpClient client, string path, int page, int size, CancellationToken ct)
    {
        var separator = path.Contains('?') ? '&' : '?';
        var result = await client.GetFromJsonAsync<PageResponse<JsonElement>>($"{path}{separator}page={page}&pageSize={size}", ct);
        Assert.IsNotNull(result);
        Assert.AreEqual(page, result.Page);
        Assert.AreEqual(size, result.PageSize);
        return $"{result.Total}/{string.Join(',', result.Items.Select(row => row.GetProperty("id").GetInt64()))}";
    }
}
