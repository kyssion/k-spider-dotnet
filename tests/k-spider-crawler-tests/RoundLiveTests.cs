using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

/// <summary>采集场景共用此测试类和 Live 分类。每例独占一个 schema，外站响应使用仓库夹具。</summary>
[TestClass]
[TestCategory("Live")]
public sealed partial class RoundLiveTests : IAsyncDisposable
{
    private readonly string _schema = $"m3_{Guid.NewGuid():N}";
    private readonly CancellationToken _ct = CancellationToken.None;
    private readonly AdapterRegistry _registry = AdapterRegistry.Discover(typeof(AdapterRegistry).Assembly);
    private NpgsqlConnection _db = null!;
    // 连接打开后驱动会隐藏密码，模拟重启必须复用初始化时的隔离配置。
    private string _connectionString = null!;
    private RoundRepository _store = null!;
    private CrawlerRegistration _node = null!;

    /// <summary>各场景从相同的业务基线启动，默认查询路径只指向本例的测试 schema。</summary>
    [TestInitialize]
    public async Task PrepareAsync()
    {
        var connection = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_DB");
        if (string.IsNullOrWhiteSpace(connection))
        {
            Assert.Inconclusive("需要有独立 schema 创建权限的 K_SPIDER_LIVE_DB");
        }

        // search_path 不含 public，禁止把测试数据写入已有业务表。
        var builder = new NpgsqlConnectionStringBuilder(connection) { SearchPath = _schema, Pooling = false };
        _connectionString = builder.ConnectionString;
        _db = new NpgsqlConnection(_connectionString);
        await _db.OpenAsync(_ct);
        await ExecuteAsync($"CREATE SCHEMA {_schema}");
        foreach (var file in new[] { "001_business_tables.sql", "002_sys_tables.sql" })
        {
            await ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", file), _ct));
        }
        await ExecuteAsync("""
            INSERT INTO channel_category(name,path) VALUES ('统计局','统计局');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,write_mode)
            VALUES (1,'最新发布','stats.zxfb.list','stats.zxfb.detail','skip');
            """);
        _node = new CrawlerRegistration(_registry);
        _store = new RoundRepository(_connectionString);
    }

    /// <summary>初始化可能在打开连接前失败，只通过仍可用的连接清理本例创建的 schema。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_db is null)
        {
            return;
        }
        await using var connection = _db;
        if (connection.State == System.Data.ConnectionState.Open)
        {
            await ExecuteAsync($"DROP SCHEMA IF EXISTS {_schema} CASCADE");
        }
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var command = new NpgsqlCommand(sql, _db);
        await command.ExecuteNonQueryAsync(_ct);
    }

    private async Task<T> ScalarAsync<T>(string sql)
    {
        await using var command = new NpgsqlCommand(sql, _db);
        return (T)(await command.ExecuteScalarAsync(_ct))!;
    }

    /// <summary>确认另一连接已经等在本例持有的锁上，避免靠固定延时猜测取消或换代时机。</summary>
    private async Task WaitForBlockedWriterAsync(CancellationToken ct)
    {
        while (true)
        {
            await ExecuteAsync("SELECT pg_stat_clear_snapshot()");
            if (await ScalarAsync<bool>("SELECT EXISTS(SELECT FROM pg_stat_activity WHERE pg_backend_pid()=ANY(pg_blocking_pids(pid)))"))
            {
                return;
            }
            await Task.Delay(10, ct);
        }
    }

    /// <summary>创建持久化派发快照，允许节点用例显式模拟推送确认尚未到达的状态。</summary>
    private async Task<Dispatch> DispatchAsync(string mode, string state = "pushed")
    {
        await using var command = new NpgsqlCommand("""
            UPDATE channel SET write_mode=@mode;
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (@node,'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1}',
                    @state,'{"dispatch_token":"initial"}') RETURNING id
            """, _db);
        command.Parameters.AddWithValue("mode", mode);
        command.Parameters.AddWithValue("node", _node.NodeId);
        command.Parameters.AddWithValue("state", state);
        return new Dispatch((long)(await command.ExecuteScalarAsync(_ct))!, _node.NodeId, "initial");
    }

    /// <summary>多处写入和派发用例以同一份统计局列表的首条记录作为输入。</summary>
    private static Listing First() => new ReleaseParser().ReadList(ReleaseTests.Fixture("list"))[0];
}
