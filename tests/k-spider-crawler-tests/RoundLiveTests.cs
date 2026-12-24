using System.Globalization;
using System.Net;
using System.Text.Json;
using KSpider.Grpc.Execution;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Scheduler;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

/// <summary>真实 PostgreSQL + 仓库响应，避免测试依赖实时站点或污染用户渠道。</summary>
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

    /// <summary>批首拒写不阻塞健康详情；同版本暂停后，输入变化立即解除旧隔离。</summary>
    [TestMethod]
    public async Task DetailRejectionYieldsAndPausesPerInput()
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""
            UPDATE sys_task SET task_detail=task_detail || '{"batch_limit":2}'::jsonb;
            ALTER TABLE data_detail ADD CONSTRAINT reject_first CHECK (source_id <> 1);
            """);
        var calls = new List<Uri>();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var address = request.RequestUri!;
            var list = address == ReleaseList.Home;
            if (!list)
            {
                calls.Add(address);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(ReleaseTests.Fixture(list ? "list" : "detail")),
            };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var error = await Assert.ThrowsExactlyAsync<RoundEngine.DetailWriteException>(() => engine.RunAsync(task, _ct));
        Assert.AreEqual("本轮存在已隔离的详情写入故障", RoundEngine.Describe(error));
        Assert.AreEqual(2, calls.Distinct().Count());
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT source_id FROM data_detail"));
        Assert.AreEqual("1", await ScalarAsync<string>("SELECT extra->>'added' FROM sys_task"));
        var round = await _store.LoadAsync(task, _ct);
        var original = await ScalarAsync<byte[]>("SELECT raw FROM data_source WHERE id=1");
        var address = calls[0];
        var detail = ReleaseTests.Fixture("detail");
        var id = await ScalarAsync<long>("SELECT id FROM sys_detail_fault");
        await ExecuteAsync("UPDATE data_source SET extra=jsonb_build_object('fail_count',2) WHERE id=1");
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Assert.AreEqual(attempt, await ScalarAsync<int>("SELECT attempts FROM sys_detail_fault"));
            Assert.IsTrue(await ScalarAsync<bool>("SELECT last_error LIKE '%23514%' FROM sys_detail_fault"));
            Assert.AreEqual(id, await ScalarAsync<long>("SELECT id FROM sys_detail_fault"));
            if (attempt == 5)
            {
                Assert.IsTrue(await ScalarAsync<bool>("SELECT next_attempt_at IS NULL FROM sys_detail_fault"));
                break;
            }
            Assert.AreEqual(5 << (attempt - 1), await ScalarAsync<int>(
                "SELECT round(extract(epoch FROM next_attempt_at-update_time))::int FROM sys_detail_fault"));
            Assert.IsNull(await _store.TakeAsync(round, _ct));
            await ExecuteAsync("UPDATE sys_detail_fault SET next_attempt_at=now()-interval '1 second'");
            var retry = await _store.TakeAsync(round, _ct);
            Assert.IsNotNull(retry);
            Assert.IsFalse(await _store.SaveDetailAsync(task, retry, address, detail, _ct));
        }
        Assert.IsNull(await _store.TakeAsync(round, _ct));
        Assert.AreEqual("2", await ScalarAsync<string>("SELECT extra->>'fail_count' FROM data_source WHERE id=1"));
        CollectionAssert.AreEqual(original, await ScalarAsync<byte[]>("SELECT raw FROM data_source WHERE id=1"));
        await ExecuteAsync("UPDATE data_source SET write_mode='overwrite' WHERE id=1");
        var changed = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(changed);
        Assert.IsFalse(await _store.SaveDetailAsync(task, changed, address, detail, _ct));
        Assert.AreNotEqual(id, await ScalarAsync<long>("SELECT id FROM sys_detail_fault"));
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT attempts FROM sys_detail_fault"));
        await ExecuteAsync("""
            ALTER TABLE data_detail DROP CONSTRAINT reject_first;
            UPDATE sys_detail_fault SET next_attempt_at=now()-interval '1 second';
            """);
        var recovered = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(recovered);
        Assert.IsTrue(await _store.SaveDetailAsync(task, recovered, address, detail, _ct));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_detail_fault"));
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
    }

    /// <summary>新浪列表和详情不同域名，详情站要求冷却，模拟后续同进程执行和替换进程。</summary>
    [TestMethod]
    public async Task SharedCooldownDoesNotChargeUnsentDetails()
    {
        var rule = RuleTests.Mixed with { BatchLimit = 1, DiscoveryLimit = 10000 };
        var snapshot = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip", rule);
        var calls = 0;
        DateTime? until = null;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var url = request.RequestUri!;
            if (url.Host == rule.Page(1).Host)
            {
                var list = url == rule.Page(1) ? "roll_page1.json" : "roll_page2.json";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RuleTests.Sina(list)) };
            }
            calls++;
            return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Headers = { RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(20)) },
            };
        });
        using var client = new HttpClient(handler);
        var domains = new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]);
        using var a = new HttpGateway(client, TimeProvider.System, domains);
        using var b = new HttpGateway(client, TimeProvider.System, domains);
        foreach (var gateway in new[] { a, a, b })
        {
            var task = await DispatchAsync("skip");
            await using var command = new NpgsqlCommand("""
                UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
                WHERE id=@id
                """, _db);
            command.Parameters.AddWithValue("id", task.Id);
            command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
            await command.ExecuteNonQueryAsync(_ct);
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            var engine = new RoundEngine(new ChannelBindings(_registry), gateway, new RoundRepository(_connectionString));
            var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(1, await _store.FinishAsync(task, RoundEngine.Describe(error), _ct));
            await ExecuteAsync("UPDATE sys_task SET status='abandoned' WHERE status='run_failed'");
            var failed = await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='failed' AND extra->>'fail_count'='1'");
            Assert.AreEqual(1L, failed);
            Assert.AreEqual(1, calls);
            var current = await ScalarAsync<DateTime>("SELECT cooldown_until FROM sys_host_cooldown WHERE last_error IS NOT NULL");
            if (until is not null)
            {
                Assert.AreEqual(until, current);
                StringAssert.Contains(RoundEngine.Describe(error), "冷却中");
            }
            until = current;
            Assert.IsTrue(await ScalarAsync<bool>("SELECT cooldown_until>now()+interval '19 minutes' FROM sys_host_cooldown WHERE last_error IS NOT NULL"));
            Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='running'"));
        }
        await ExecuteAsync("UPDATE sys_host_cooldown SET cooldown_until=now()-interval '1 second' WHERE last_error IS NOT NULL");
        var token = await _store.AcquireHostAsync(rule.DetailHost!, _ct);
        await _store.ReleaseHostAsync(rule.DetailHost!, token, null, null, null);
    }

    /// <summary>第二页失败保留前页并允许异域回填，重派重新扫描滚动后的首页，跨页重复不占新配额。</summary>
    [TestMethod]
    public async Task FailedPagePreservesSavedLinksAcrossRedispatch()
    {
        var task = await DispatchAsync("skip");
        var rule = RuleTests.Mixed with { BatchLimit = 1, DiscoveryLimit = 3 };
        var snapshot = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip", rule);
        await using var command = new NpgsqlCommand("""
            UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
            """, _db);
        command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
        await command.ExecuteNonQueryAsync(_ct);
        var page = RuleTests.Sina("roll_page1.json");
        var next = RuleTests.Sina("roll_page2.json");
        var restarted = false;
        var requests = new List<Uri>();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var url = request.RequestUri!;
            requests.Add(url);
            if (!restarted && url == rule.Page(2))
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            var raw = url.Host == rule.DetailHost ? RuleTests.Sina("detail.html") : restarted ? next : page;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        var domains = new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]);
        using var gateway = new HttpGateway(client, TimeProvider.System, domains);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var error = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
        Assert.AreEqual(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.AreEqual(3L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT source_id FROM data_detail"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT extra @> '{"completed_pages":1,"failed_page":2,"list_complete":false,"listed":3,"list_stop_reason":"read_error"}' FROM sys_task
            """));
        await ExecuteAsync("""
            UPDATE sys_task SET status='pushed',extra=extra || '{"dispatch_token":"next"}';
            UPDATE sys_host_cooldown SET cooldown_until=now()-interval '1 second' WHERE last_error IS NOT NULL;
            """);
        restarted = true;
        requests.Clear();
        var replacement = task with { Token = "next" };
        Assert.IsTrue(await _store.ClaimAsync(replacement, _ct));
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() => _store.RecordFailedPageAsync(task, 1, _ct));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT NOT (extra ? 'list_stop_reason') FROM sys_task"));
        using var second = new HttpGateway(client, TimeProvider.System, domains);
        await new RoundEngine(new ChannelBindings(_registry), second, new RoundRepository(_connectionString)).RunAsync(replacement, _ct);
        Assert.AreEqual(rule.Page(1), requests[0]);
        Assert.AreEqual(6L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT max(source_id) FROM data_detail"));
        var parser = new JsonRuleParser();
        var unique = new[] { page, next }.Sum(raw => parser.Read(raw, rule, rule.Page(1)).DistinctBy(x => x.Address).Count());
        Assert.AreEqual(unique - 6, await ScalarAsync<int>("SELECT (extra->>'unlisted')::int FROM sys_task"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT NOT (extra ? 'failed_page') AND extra @> '{"completed_pages":2,"list_complete":true,"listed":6}'
            FROM sys_task
            """));
    }

    /// <summary>并发持有者互斥，超时旧令牌不能释放新许可，绝对日期按数据库时钟判断。</summary>
    [TestMethod]
    public async Task HostPermitFencesOldOwnersAndFailsClosed()
    {
        var host = ReleaseList.Home.Host;
        var stale = await _store.AcquireHostAsync(host, _ct);
        await ExecuteAsync("UPDATE sys_host_cooldown SET lease_until=now()-interval '1 second'");
        var expired = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => _store.AcquireHostAsync(host, _ct));
        Assert.IsTrue(SourceFailure.WasDeferred(expired));
        // 只模拟管理员核对后的结果。恢复编号和时间保护由控制台集成测试验证。
        await ExecuteAsync("UPDATE sys_host_cooldown SET lease_token=NULL,lease_until=NULL WHERE lease_until<=now()");
        var current = await _store.AcquireHostAsync(host, _ct);
        await Assert.ThrowsExactlyAsync<KDbException>(() => _store.ReleaseHostAsync(host, stale, null, null, null));
        Assert.AreEqual(current, await ScalarAsync<Guid>("SELECT lease_token FROM sys_host_cooldown"));
        var calls = 0;
        using var handler = new ReleaseTests.ResponseHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var replacement = new RoundRepository(_connectionString);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var pending = gateway.GetAsync(ReleaseList.Home, deadline.Token, store: replacement);
        await Task.Delay(300, deadline.Token);
        Assert.IsFalse(pending.IsCompleted);
        var date = new DateTimeOffset(await ScalarAsync<DateTime>("SELECT now()+interval '1 hour'"));
        await _store.ReleaseHostAsync(host, current, "来源响应 HTTP 429", null, date);
        var failure = await Assert.ThrowsExactlyAsync<HttpRequestException>(() => pending);
        Assert.IsTrue(SourceFailure.WasDeferred(failure));
        Assert.AreEqual(date.UtcDateTime, await ScalarAsync<DateTime>("SELECT cooldown_until FROM sys_host_cooldown"));
        await ExecuteAsync("ALTER TABLE sys_host_cooldown RENAME TO unavailable");
        await Assert.ThrowsExactlyAsync<KDbException>(() => gateway.GetAsync(ReleaseList.Home, deadline.Token, store: replacement));
        Assert.AreEqual(0, calls);
    }

    /// <summary>覆盖相同字节仍退避；真实换版后再变回原值不复活旧编号。统计拒写必须整笔回滚。</summary>
    [TestMethod]
    public async Task OverwriteInvalidatesOnlyChangedInputsAndTaskFailuresRollBack()
    {
        var task = await DispatchAsync("overwrite");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var row = First();
        var detail = ReleaseTests.Fixture("detail");
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var resource = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(resource);
        await ExecuteAsync("ALTER TABLE data_detail ADD CONSTRAINT reject_detail CHECK (source_id<>1)");
        Assert.IsFalse(await _store.SaveDetailAsync(task, resource, row.Address, detail, _ct));
        await ExecuteAsync("UPDATE sys_detail_fault SET attempts=5,next_attempt_at=NULL");
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        Assert.IsNull(await _store.TakeAsync(round, _ct));
        var replacement = new ReleaseParser().ReadList(ReleaseTests.Fixture("list"))[1];
        await _store.SaveListAsync(round, "stats.zxfb", [row with { Raw = replacement.Raw }], _ct);
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var restored = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(restored);
        await ExecuteAsync("""
            ALTER TABLE data_detail DROP CONSTRAINT reject_detail;
            ALTER TABLE sys_task ADD CONSTRAINT reject_stats CHECK (NOT (extra ? 'added'));
            """);
        await Assert.ThrowsExactlyAsync<KDbException>(() => _store.SaveDetailAsync(task, restored, row.Address, detail, _ct));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_detail_fault"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual("running", await ScalarAsync<string>("SELECT exec_status FROM data_source"));
    }

    /// <summary>持久任务使用跨域的混合格式，数据库当前渠道仍是统计局，故能检出误读当前配置。</summary>
    [TestMethod]
    public async Task FrozenMixedRoundPagesAndPersistsExactRawData()
    {
        var task = await DispatchAsync("append");
        var rule = RuleTests.Mixed;
        var snapshot = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip", rule);
        await using var command = new NpgsqlCommand("""
            UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
            """, _db);
        command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
        await command.ExecuteNonQueryAsync(_ct);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var requests = new List<Uri>();
        var detail = RuleTests.Sina("detail.html");
        var page = RuleTests.Sina("roll_page1.json");
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var target = request.RequestUri!;
            requests.Add(target);
            var raw = target == rule.Page(1) ? page :
                target == rule.Page(2) ? RuleTests.Sina("roll_page2.json") : detail;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        var domains = new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]);
        using var gateway = new HttpGateway(client, TimeProvider.System, domains);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        await engine.RunAsync(task, _ct);
        var first = new JsonRuleParser().Read(page, rule, rule.Page(1)).First();
        CollectionAssert.AreEqual(new[] { rule.Page(1), rule.Page(2), first.Address }, requests);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual("skip", await ScalarAsync<string>("SELECT write_mode FROM data_source"));
        Assert.AreEqual("web.json.list", await ScalarAsync<string>("SELECT adapter FROM data_source"));
        Assert.AreEqual("web.html.detail", await ScalarAsync<string>("SELECT adapter FROM data_detail"));
        Assert.AreEqual("success", await ScalarAsync<string>("SELECT exec_status FROM data_source"));
        Assert.AreEqual(rule.ListUrl, await ScalarAsync<string>("SELECT extra->'crawl'->>'list_url' FROM data_source"));
        Assert.AreEqual(first.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        CollectionAssert.AreEqual(first.Raw, await ScalarAsync<byte[]>("SELECT raw FROM data_source"));
        CollectionAssert.AreEqual(detail, await ScalarAsync<byte[]>("SELECT raw FROM data_detail"));
    }

    /// <summary>每经使用同域 HTML 列表，验证真实渠道轮写入原文并保留发现时的规则。</summary>
    [TestMethod]
    public Task NbdPresetPersistsMatchingSourceAndDetail() =>
        CheckHtmlRoundAsync("nbd", "nbd_article_list_toutiao.html", "nbd_article_detail.html");

    [TestMethod]
    [DataRow("csrc", "csrc_policy_list.html", "csrc_policy_detail.html")]
    [DataRow("ths", "ths_article_list_today.html", "ths_article_detail.html")]
    public Task NewsRoundPreservesSourceAndDetail(string code, string list, string detail) =>
        CheckHtmlRoundAsync(code, list, detail);

    private async Task CheckHtmlRoundAsync(string code, string list, string detail)
    {
        var task = await DispatchAsync("skip");
        var snapshot = RuleTests.Preset(code);
        var rule = snapshot.Crawl!;
        await using var command = new NpgsqlCommand("""
            UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
            """, _db);
        command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
        await command.ExecuteNonQueryAsync(_ct);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var page = await File.ReadAllBytesAsync(Path.Combine(root, list), _ct);
        var article = await File.ReadAllBytesAsync(Path.Combine(root, detail), _ct);
        var second = code == "ths" ? await File.ReadAllBytesAsync(Path.Combine(root, "ths_article_list_today_p2.html"), _ct) : null;
        var bindings = new ChannelBindings(_registry);
        var first = bindings.Rules(snapshot.SourceAdapter).Read(page, rule, rule.Page(1)).First();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var bytes = request.RequestUri == rule.Page(1) ? page :
                second != null && request.RequestUri == rule.Page(2) ? second :
                request.RequestUri == first.Address ? article : throw new InvalidOperationException("意外的文章地址");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host]));
        await new RoundEngine(bindings, gateway, _store).RunAsync(task, _ct);
        Assert.AreEqual(code == "ths" ? 3 : 2, handler.Calls);
        Assert.AreEqual(snapshot.SourceAdapter, await ScalarAsync<string>("SELECT adapter FROM data_source"));
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual(rule.ListUrl, await ScalarAsync<string>("SELECT extra->'crawl'->>'list_url' FROM data_source"));
        Assert.AreEqual(first.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        CollectionAssert.AreEqual(first.Raw, await ScalarAsync<byte[]>("SELECT raw FROM data_source"));
        CollectionAssert.AreEqual(article, await ScalarAsync<byte[]>("SELECT raw FROM data_detail"));
    }

    [TestMethod]
    public async Task RetryReadsOriginalResourceRuleAfterChannelChanges()
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var rule = RuleTests.Mixed;
        var page = rule.Page(2);
        var old = new JsonRuleParser().Read(RuleTests.Sina("roll_page2.json"), rule, page).First();
        await _store.SaveListAsync(round with
        {
            Source = "web.json.list",
            Detail = "web.html.detail",
            Crawl = rule,
        }, "web", [old], _ct);

        // 列表已切回统计局，本轮单条回填应优先恢复上次中断的资源。
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri == ReleaseList.Home
                ? ReleaseTests.Fixture("list") : RuleTests.Sina("detail.html")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System,
            new CrawlDomains([ReleaseList.Home.Host, rule.DetailHost!]));
        await new RoundEngine(new ChannelBindings(_registry), gateway, _store).RunAsync(task, _ct);
        Assert.AreEqual(old.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        Assert.AreEqual(page.AbsoluteUri, await ScalarAsync<string>("SELECT extra->'crawl'->>'list_url' FROM data_source WHERE id=1"));
        Assert.AreEqual("pending", await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=2"));
    }

    /// <summary>复用同站的登记详情来检查选取地址，标题和正文匹配由同篇用例独立验证。</summary>
    [TestMethod]
    [DataRow("csrc", "csrc_policy_list.html", "csrc_policy_detail.html", "overwrite")]
    [DataRow("ths", "ths_article_list_today.html", "ths_article_detail.html", "overwrite")]
    [DataRow("csrc", "csrc_policy_list.html", "csrc_policy_detail.html", "skip")]
    public async Task ThreeRoundsSeparateUpdatesAndNewDetails(string code, string list, string detail, string mode)
    {
        var snapshot = RuleTests.Preset(code) with { WriteMode = mode };
        var rule = snapshot.Crawl!;
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var page = await File.ReadAllBytesAsync(Path.Combine(root, list), _ct);
        var article = await File.ReadAllBytesAsync(Path.Combine(root, detail), _ct);
        var second = code == "ths" ? await File.ReadAllBytesAsync(Path.Combine(root, "ths_article_list_today_p2.html"), _ct) : null;
        var bindings = new ChannelBindings(_registry);
        var parser = bindings.Rules(snapshot.SourceAdapter);
        var addresses = parser.Read(page, rule, rule.Page(1)).Select(row => row.Address).ToHashSet();
        if (second != null)
        {
            addresses.UnionWith(parser.Read(second, rule, rule.Page(2)).Select(row => row.Address));
        }
        var requests = new List<Uri>();
        var page2 = 0;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var target = request.RequestUri!;
            byte[] raw;
            if (target == rule.Page(1))
            {
                raw = page;
            }
            else if (second != null && target == rule.Page(2))
            {
                page2++;
                raw = second;
            }
            else
            {
                Assert.IsTrue(addresses.Contains(target));
                requests.Add(target);
                raw = article;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host]));
        var engine = new RoundEngine(bindings, gateway, _store);
        for (var pass = 0; pass < 3; pass++)
        {
            var task = await DispatchAsync(mode);
            await using var command = new NpgsqlCommand("UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb) WHERE id=@id", _db);
            command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
            command.Parameters.AddWithValue("id", task.Id);
            await command.ExecuteNonQueryAsync(_ct);
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            await engine.RunAsync(task, _ct);
            await ExecuteAsync("UPDATE sys_task SET status='success' WHERE status='running'");
        }
        var stored = await ScalarAsync<long>("SELECT count(*) FROM data_detail");
        var expected = mode == "skip" ? 3 : 1;
        Assert.AreEqual(code == "ths" ? 50 : 16, addresses.Count);
        Assert.AreEqual(0, page2);
        Assert.AreEqual(expected, requests.Distinct().Count());
        Assert.AreEqual((long)expected, stored);
        Assert.AreEqual((long)expected, await ScalarAsync<long>("SELECT sum((extra->>'added')::int) FROM sys_task"));
        Assert.AreEqual(3L - expected, await ScalarAsync<long>("SELECT sum((extra->>'updated')::int) FROM sys_task"));
        Assert.AreEqual(3L, await ScalarAsync<long>("SELECT sum((extra->>'listed')::int) FROM sys_task"));
        Assert.AreEqual(3, requests.Count);
    }

    [TestMethod]
    public async Task IncompatibleHistoryYieldsToHealthyRowsAndRecovers()
    {
        var first = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(first, _ct));
        var round = await _store.LoadAsync(first, _ct);
        var rule = RuleTests.Mixed;
        var old = new JsonRuleParser().Read(RuleTests.Sina("roll_page2.json"), rule, rule.Page(2)).First();
        await _store.SaveListAsync(round with
        {
            Source = "web.json.list",
            Detail = "web.html.detail",
            Crawl = rule,
        }, "web", [old], _ct);
        await ExecuteAsync("UPDATE sys_task SET status='abandoned'");
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri == ReleaseList.Home ? ReleaseTests.Fixture("list") : ReleaseTests.Fixture("detail")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([ReleaseList.Home.Host]));
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        for (var pass = 1; pass <= 3; pass++)
        {
            var task = await DispatchAsync("skip");
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            await engine.RunAsync(task, _ct);
            var oldState = await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=1");
            var pending = await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='pending'");
            var done = await ScalarAsync<long>("SELECT count(*) FROM data_detail");
            Assert.AreEqual("pending", oldState);
            Assert.AreEqual(1L, pending);
            Assert.AreEqual((long)pass, done);
            Assert.AreEqual(rule.DetailHost, await ScalarAsync<string>("SELECT extra->>'wait_host' FROM data_source WHERE id=1"));
            await ExecuteAsync("UPDATE sys_task SET status='abandoned' WHERE status='running'");
        }

        var recovery = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(recovery, _ct));
        using var capable = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(request.RequestUri == ReleaseList.Home ? ReleaseTests.Fixture("list") : RuleTests.Sina("detail.html")),
        });
        using var capableClient = new HttpClient(capable);
        using var compatible = new HttpGateway(capableClient, TimeProvider.System,
            new CrawlDomains([ReleaseList.Home.Host, rule.DetailHost!]));
        await new RoundEngine(new ChannelBindings(_registry), compatible, _store).RunAsync(recovery, _ct);
        Assert.AreEqual(old.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail WHERE source_id=1"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE extra ? 'wait_host'"));
    }

    private static Listing First() => new ReleaseParser().ReadList(ReleaseTests.Fixture("list"))[0];

    [TestMethod]
    [DataRow("skip", 1)]
    [DataRow("overwrite", 1)]
    [DataRow("append", 2)]
    public async Task ReplayAndNextWindowPreserveModeAndWatermark(string mode, int expected)
    {
        var row = First();
        var detail = ReleaseTests.Fixture("detail");
        var initial = await DispatchAsync(mode);
        DateTime firstUpdate = default;
        for (var pass = 0; pass < 3; pass++)
        {
            var task = pass == 2 ? await DispatchAsync(mode) : initial;
            if (pass == 1)
            {
                // 模拟已提交内容但未提交终态时重派同一任务。
                await ExecuteAsync("""UPDATE sys_task SET status='pushed',extra='{"dispatch_token":"again"}'""");
                task = task with { Token = "again" };
            }
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            var round = await _store.LoadAsync(task, _ct);
            var changed = await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
            var resource = await _store.TakeAsync(round, _ct);
            if (pass == 0 || mode == "overwrite" || mode == "append" && pass == 2)
            {
                Assert.AreEqual(1, changed);
                Assert.IsNotNull(resource);
                Assert.AreEqual(mode, resource.Mode);
                CollectionAssert.AreEqual(row.Raw, resource.Raw);
                await _store.SaveDetailAsync(task, resource, row.Address, detail, _ct);
            }
            else
            {
                Assert.AreEqual(0, changed);
                Assert.IsNull(resource);
            }
            var updated = await ScalarAsync<DateTime>("SELECT max(update_time) FROM data_detail");
            if (pass == 0)
            {
                firstUpdate = updated;
                continue;
            }
            Assert.AreEqual(mode == "overwrite" || mode == "append" && pass == 2, updated > firstUpdate);
            Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));
        }

        Assert.AreEqual(expected, await ScalarAsync<int>("SELECT count(*)::int FROM data_source"));
        Assert.AreEqual(expected, await ScalarAsync<int>("SELECT count(*)::int FROM data_detail"));
        Assert.AreEqual(expected, await ScalarAsync<int>("""
            SELECT count(*)::int FROM data_detail d JOIN data_source s ON d.source_id=s.id
            WHERE s.exec_status='success' AND d.channel_id=s.channel_id AND d.write_mode=s.write_mode
              AND d.record_key=s.record_key AND d.adapter=s.detail_adapter
            """));
        CollectionAssert.AreEqual(detail, await ScalarAsync<byte[]>("SELECT raw FROM data_detail ORDER BY update_time,id LIMIT 1"));
    }

    /// <summary>排队时过期不再接单，执行时过期不允许新批次或迟到终态。</summary>
    [TestMethod]
    public async Task DeadlineGuardsClaimsWritesAndResults()
    {
        var task = await DispatchAsync("overwrite");
        await ExecuteAsync("""
            UPDATE sys_task SET create_time=now()-interval '2 minutes',
            task_detail=task_detail || '{"max_runtime_seconds":10}'::jsonb
            """);
        Assert.IsFalse(await _store.ClaimAsync(task, _ct));
        await ExecuteAsync("UPDATE sys_task SET status='running'");
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() => _store.TakeAsync(
            new ChannelRound(task, DateTime.UtcNow, 1, 1, "s", "d", "overwrite"), _ct));
        Assert.AreEqual(0, await _store.FinishAsync(task, null, _ct));
    }

    [TestMethod]
    public async Task StaleDispatchCannotCommitAndDatabaseErrorsLeaveDataRetriesUntouched()
    {
        var task = await DispatchAsync("skip");
        Assert.IsFalse(await _store.ClaimAsync(task with { Node = Guid.NewGuid() }, _ct));
        Assert.IsFalse(await _store.ClaimAsync(task with { Token = "old" }, _ct));
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        Assert.IsFalse(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var row = First();
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var resource = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(resource);
        var bytes = ReleaseTests.Fixture("detail");
        await Assert.ThrowsExactlyAsync<KDbException>(() =>
            _store.SaveDetailAsync(task, resource with { Id = long.MaxValue }, row.Address, bytes, _ct));
        Assert.AreEqual("{}", await ScalarAsync<string>("SELECT extra::text FROM data_source"));

        await ExecuteAsync("""UPDATE sys_task SET extra='{"dispatch_token":"next"}'""");
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() =>
            _store.SaveDetailAsync(task, resource, row.Address, bytes, _ct));
        Assert.AreEqual(0, await _store.FinishAsync(task, null, _ct));
        var next = task with { Token = "next" };
        var resumed = await _store.TakeAsync(round with { Dispatch = next }, _ct);
        Assert.AreEqual(resource.Id, resumed?.Id);
        await ExecuteAsync("UPDATE sys_task SET status='cancelled'");
        await Assert.ThrowsExactlyAsync<DispatchLostException>(() =>
            _store.FailAsync(next, resource, "不应写入", _ct));
        Assert.AreEqual(0, await _store.FinishAsync(next, null, _ct));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual("{}", await ScalarAsync<string>("SELECT extra::text FROM data_source"));
    }

    [TestMethod]
    public async Task InvalidDetailBacksOffAndLaterRecoversWithResourceSnapshot()
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var row = First();
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var resource = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(resource);
        await _store.FailAsync(task, resource, "页面结构无效", _ct);
        Assert.IsNull(await _store.TakeAsync(round, _ct));
        Assert.AreEqual("1", await ScalarAsync<string>("SELECT extra->>'fail_count' FROM data_source WHERE exec_status='failed'"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        await ExecuteAsync("""
            UPDATE channel SET write_mode='append',detail_adapter='future';
            UPDATE data_source SET extra=extra || jsonb_build_object('next_retry_at',now()-interval '1 second')
            """);
        var retry = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(retry);
        Assert.AreEqual("stats.zxfb.detail", retry.Detail);
        Assert.AreEqual("skip", retry.Mode);
        await _store.SaveDetailAsync(task, retry, row.Address, ReleaseTests.Fixture("detail"), _ct);
        Assert.AreEqual("{}", await ScalarAsync<string>("SELECT extra::text FROM data_source WHERE exec_status='success'"));
        Assert.AreEqual("skip", await ScalarAsync<string>("SELECT write_mode FROM data_detail"));
    }

    /// <summary>真实两页先保存全部不同链接。次轮列表滚动后仍可恢复上次未抓详情的资源。</summary>
    [TestMethod]
    public async Task DiscoveryPersistsBeyondOneDetailAndSurvivesRestart()
    {
        var rule = RuleTests.Mixed with { DiscoveryLimit = 10000, BatchLimit = 1 };
        var parser = new JsonRuleParser();
        var pages = new[] { RuleTests.Sina("roll_page1.json"), RuleTests.Sina("roll_page2.json") };
        var rows = pages.SelectMany((body, i) => parser.Read(body, rule, rule.Page(i + 1)))
            .DistinctBy(r => r.Address).ToArray();
        Assert.IsTrue(rows.Length > 50);
        var fetched = new List<Uri>();
        var pass = 0;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var url = request.RequestUri!;
            byte[] body;
            if (url.Host == rule.Page(1).Host)
            {
                body = pass == 0 && url == rule.Page(1) ? pages[0] : pages[1];
            }
            else
            {
                fetched.Add(url);
                body = RuleTests.Sina("detail.html");
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host, rule.DetailHost!]));
        for (; pass < 2; pass++)
        {
            var task = await DispatchAsync("skip");
            var snapshot = new ChannelExecution(1, "web.json.list", "web.html.detail", "skip", rule);
            await using var command = new NpgsqlCommand("""
                UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
                WHERE id=@id
                """, _db);
            command.Parameters.AddWithValue("id", task.Id);
            command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
            await command.ExecuteNonQueryAsync(_ct);
            var store = new RoundRepository(_connectionString);
            Assert.IsTrue(await store.ClaimAsync(task, _ct));
            await new RoundEngine(new ChannelBindings(_registry), gateway, store).RunAsync(task, _ct);
            Assert.AreEqual(1, await store.FinishAsync(task, null, _ct));
            Assert.AreEqual(rows.Length, await ScalarAsync<int>("SELECT count(*)::int FROM data_source"));
            Assert.AreEqual(pass + 1, await ScalarAsync<int>("SELECT count(*)::int FROM data_detail"));
            Assert.IsFalse(await ScalarAsync<bool>("SELECT bool_or((extra->'crawl') ? 'discovery_limit') FROM data_source"));
            Assert.AreEqual(rows.Length - pass - 1, await ScalarAsync<int>("SELECT count(pending_since)::int FROM data_source"));
            Assert.AreEqual(pass == 0 ? rows.Length : 0, await ScalarAsync<int>("SELECT (extra->>'listed')::int FROM sys_task ORDER BY id DESC LIMIT 1"));
            Assert.AreEqual(0, await ScalarAsync<int>("SELECT (extra->>'unlisted')::int FROM sys_task ORDER BY id DESC LIMIT 1"));
        }
        CollectionAssert.AreEqual(rows.Take(2).Select(r => r.Address).ToArray(), fetched.ToArray());
        CollectionAssert.AreEqual(rows.Last().Raw, await ScalarAsync<byte[]>("SELECT raw FROM data_source ORDER BY id DESC LIMIT 1"));
    }

    /// <summary>卡在扫描边界时能写满默认预算，不对未扫描的部分推测遗漏数。</summary>
    [TestMethod]
    public async Task FullDiscoveryWindowReportsScanBoundary()
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var rule = RuleTests.Mixed with { DiscoveryLimit = 10000, BatchLimit = 20 };
        round = round with { Limit = 20, Source = "web.json.list", Detail = "web.html.detail", Crawl = rule };
        // 仓储容量用例只扩展去重键，条目原文取自已登记的响应，不发起网络请求。
        var sample = new JsonRuleParser().Read(RuleTests.Sina("roll_page1.json"), rule, rule.Page(1)).First();
        var rows = Enumerable.Range(1, 10000)
            .Select(i => sample with { Address = new Uri(sample.Address, $"?item={i}") }).ToArray();
        Assert.AreEqual(10000, await _store.SaveListAsync(round, "web", rows, _ct));
        Assert.AreEqual(10000L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='pending'"));
        using var report = JsonDocument.Parse(await ScalarAsync<string>("SELECT extra::text FROM sys_task"));
        Assert.IsTrue(report.RootElement.GetProperty("scan_capped").GetBoolean());
        Assert.IsTrue(report.RootElement.GetProperty("discovery_limit_hit").GetBoolean());
        Assert.AreEqual(0, report.RootElement.GetProperty("unlisted").GetInt32());
    }

    /// <summary>同一集合分轮回补，已登记的键不消耗预算，准确区分恰好满额和超额。</summary>
    [TestMethod]
    public async Task DiscoveryCountsOnlyNewKeysAndClearsPressure()
    {
        var rows = new JsonRuleParser().Read(RuleTests.Sina("roll_page1.json"), RuleTests.Mixed, RuleTests.Mixed.Page(1))
            .DistinctBy(r => r.Address).Take(4).ToArray();
        Assert.HasCount(4, rows);
        foreach (var (written, missed, hit) in new[] { (2, 2, true), (2, 0, true), (0, 0, false) })
        {
            var task = await DispatchAsync("skip");
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            var round = await _store.LoadAsync(task, _ct);
            var rule = RuleTests.Mixed with { DiscoveryLimit = 2 };
            round = round with { Source = "web.json.list", Detail = "web.html.detail", Crawl = rule };
            Assert.AreEqual(written, await _store.SaveListAsync(round, "web", rows, _ct));
            using var report = JsonDocument.Parse(await ScalarAsync<string>("SELECT extra::text FROM sys_task ORDER BY id DESC LIMIT 1"));
            Assert.AreEqual(missed, report.RootElement.GetProperty("unlisted").GetInt32());
            Assert.AreEqual(hit, report.RootElement.GetProperty("discovery_limit_hit").GetBoolean());
            Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));
        }
        Assert.AreEqual(4L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
    }

    /// <summary>首条长期置顶时，先前被中断而留下的第二条也应获得下一轮唯一的详情名额。</summary>
    [TestMethod]
    public async Task OlderPendingPrecedesRefreshedPinnedItem()
    {
        var items = new ReleaseParser().ReadList(ReleaseTests.Fixture("list")).Take(2).ToArray();
        var task = await DispatchAsync("overwrite");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        Assert.AreEqual(2, await _store.SaveListAsync(round with { Limit = 2 }, "stats.zxfb", items, _ct));
        var first = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(first);
        Assert.AreEqual(1L, first.Id);
        await _store.SaveDetailAsync(task, first, items[0].Address, ReleaseTests.Fixture("detail"), _ct);
        Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));

        // 新持有者重新保存了第一条，第二条仍然保留上轮的更早排队时间。
        var next = await DispatchAsync("overwrite");
        Assert.IsTrue(await _store.ClaimAsync(next, _ct));
        var current = await _store.LoadAsync(next, _ct);
        Assert.AreEqual(1, await _store.SaveListAsync(current, "stats.zxfb", items, _ct));
        var pending = await _store.TakeAsync(current, _ct);
        Assert.IsNotNull(pending);
        Assert.AreEqual(2L, pending.Id);
        CollectionAssert.AreEqual(items[1].Raw, pending.Raw);
        // 游标次序是时间、编号。第二项的编号可以更小，中途失败的行不应在同轮再次出现。
        var start = await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=2");
        await _store.FailAsync(next, pending, "内容异常", _ct);
        await ExecuteAsync("UPDATE data_source SET extra=extra-'next_retry_at' WHERE id=2");
        var pinned = await _store.TakeAsync(current, _ct, pending);
        Assert.IsNotNull(pinned);
        Assert.AreEqual(1L, pinned.Id);
        Assert.IsNull(await _store.TakeAsync(current, _ct, pinned));
        Assert.AreEqual(start, await ScalarAsync<DateTime>("SELECT pending_since FROM data_source WHERE id=2"));
    }

    [TestMethod]
    public async Task SkipContinuesBeyondExistingKeysAndWatermarkOrdersEqualTimestamps()
    {
        var items = new ReleaseParser().ReadList(ReleaseTests.Fixture("list"));
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        Assert.AreEqual(1, await _store.SaveListAsync(round, "stats.zxfb", items, _ct));
        Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));

        var next = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(next, _ct));
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"batch_limit":2}' WHERE status='running'""");
        var second = await _store.LoadAsync(next, _ct);
        Assert.AreEqual(2, await _store.SaveListAsync(second, "stats.zxfb", items, _ct));
        Assert.AreEqual(3L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        // 同批两个时间戳相同，跨页按双键继续必须能取到第三条。
        var remaining = await ScalarAsync<byte[]>("""
            SELECT raw FROM data_source WHERE (update_time,id) >
              (SELECT update_time,id FROM data_source ORDER BY update_time,id OFFSET 1 LIMIT 1)
            ORDER BY update_time,id LIMIT 1
            """);
        CollectionAssert.AreEqual(items[2].Raw, remaining);
        Assert.IsTrue(await ScalarAsync<bool>("SELECT count(DISTINCT update_time)=1 FROM data_source WHERE id>1"));
    }

    [TestMethod]
    [DataRow(HttpStatusCode.NotFound, 3, "success")]
    [DataRow(HttpStatusCode.TooManyRequests, 2, "pending")]
    public async Task MissingArticleAllowsNextItemButHostCooldownStopsBatch(
        HttpStatusCode firstStatus, int requests, string otherStatus)
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"batch_limit":2}'""");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var first = First();
        // 将有真实详情夹具的稿件排到第二位，第一位模拟单篇缺失或主机限流。
        var original = ReleaseTests.Fixture("list");
        var other = new ReleaseParser().ReadList(original)[1];
        var page = System.Text.Encoding.UTF8.GetString(original)
            .Replace(System.Text.Encoding.UTF8.GetString(first.Raw), string.Empty, StringComparison.Ordinal)
            .Replace(System.Text.Encoding.UTF8.GetString(other.Raw),
                System.Text.Encoding.UTF8.GetString(other.Raw) + System.Text.Encoding.UTF8.GetString(first.Raw),
                StringComparison.Ordinal);
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            if (request.RequestUri == other.Address)
            {
                return new HttpResponseMessage(firstStatus);
            }
            var body = request.RequestUri == ReleaseList.Home
                ? System.Text.Encoding.UTF8.GetBytes(page) : ReleaseTests.Fixture("detail");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        if (firstStatus == HttpStatusCode.NotFound)
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(first.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        }
        else
        {
            await Assert.ThrowsExactlyAsync<HttpRequestException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        }
        Assert.AreEqual(requests, handler.Calls);
        Assert.AreEqual("failed", await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=1"));
        Assert.AreEqual(otherStatus, await ScalarAsync<string>("SELECT exec_status FROM data_source WHERE id=2"));
    }

    private sealed class PendingRequest : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("请求只能由取消结束");
        }
    }

    /// <summary>没有 admin 取消帧时，节点仍在本轮到期后取消阻塞请求并释放执行名额。</summary>
    [TestMethod]
    public async Task DeadlineInterruptsRequestWithoutAdmin()
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"max_runtime_seconds":2}'::jsonb""");
        using var handler = new PendingRequest();
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        using var jobs = new NodeJobs(_node, _store, new RoundEngine(new ChannelBindings(_registry), gateway, _store),
            NullLogger<NodeJobs>.Instance, 1);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        jobs.Start(new TaskDispatch { TaskId = task.Id.ToString(CultureInfo.InvariantCulture), DispatchToken = task.Token },
            queue.Writer, stop.Token);
        await handler.Started.Task.WaitAsync(stop.Token);
        await jobs.DrainAsync().WaitAsync(stop.Token);
        Assert.AreEqual(0, jobs.Count);
        Assert.IsFalse(queue.Reader.TryRead(out _));
        Assert.AreEqual("running", await ScalarAsync<string>("SELECT status FROM sys_task"));
    }

    /// <summary>排队任务尚未写 running，取消它不会中断正占用名额的任务。</summary>
    [TestMethod]
    public async Task QueuedJobCanBeCancelledBeforeClaim()
    {
        var first = await DispatchAsync("skip");
        var second = await DispatchAsync("skip");
        using var handler = new PendingRequest();
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        using var jobs = new NodeJobs(_node, _store, new RoundEngine(new ChannelBindings(_registry), gateway, _store),
            NullLogger<NodeJobs>.Instance, 1);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var a = first.Id.ToString(CultureInfo.InvariantCulture);
        var b = second.Id.ToString(CultureInfo.InvariantCulture);
        jobs.Start(new TaskDispatch { TaskId = a, DispatchToken = first.Token }, queue.Writer, deadline.Token);
        await handler.Started.Task.WaitAsync(deadline.Token);
        jobs.Start(new TaskDispatch { TaskId = b, DispatchToken = second.Token }, queue.Writer, deadline.Token);
        Assert.IsTrue(jobs.Holds(b));
        await Task.Delay(100, deadline.Token);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM sys_task WHERE status='running'"));
        jobs.Cancel(new TaskCancel { TaskId = b, DispatchToken = second.Token });
        while (jobs.Holds(b))
        {
            await Task.Delay(10, deadline.Token);
        }
        Assert.IsTrue(jobs.Holds(a));
        jobs.Cancel(new TaskCancel { TaskId = a, DispatchToken = first.Token });
        await jobs.DrainAsync().WaitAsync(deadline.Token);
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM sys_task WHERE status='pushed'"));
    }

    [TestMethod]
    public async Task MatchingCancellationInterruptsRequestWithoutOverwritingTerminalState()
    {
        var task = await DispatchAsync("skip");
        using var handler = new PendingRequest();
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var jobs = new NodeJobs(_node, _store,
            new RoundEngine(new ChannelBindings(_registry), gateway, _store), NullLogger<NodeJobs>.Instance);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        var id = task.Id.ToString(CultureInfo.InvariantCulture);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        jobs.Start(new TaskDispatch { TaskId = id, DispatchToken = task.Token }, queue.Writer, stop.Token);
        await handler.Started.Task.WaitAsync(stop.Token);
        await ExecuteAsync("UPDATE sys_task SET status='cancelled'");
        jobs.Cancel(new TaskCancel { TaskId = id, DispatchToken = task.Token });
        await jobs.DrainAsync().WaitAsync(stop.Token);
        Assert.IsFalse(jobs.Holds(id));
        Assert.IsFalse(queue.Reader.TryRead(out _));
        Assert.AreEqual("cancelled", await ScalarAsync<string>("SELECT status FROM sys_task"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task NodeHandlesDispatchRaceAndReportsDatabaseResult(bool valid)
    {
        var task = await DispatchAsync("skip", "pushing");
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ReleaseTests.Fixture(request.RequestUri == ReleaseList.Home || !valid ? "list" : "detail")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var jobs = new NodeJobs(_node, _store, engine, NullLogger<NodeJobs>.Instance);
        var queue = System.Threading.Channels.Channel.CreateUnbounded<NodeMessage>();
        var dispatch = new TaskDispatch { TaskId = task.Id.ToString(CultureInfo.InvariantCulture), DispatchToken = task.Token };
        jobs.Start(dispatch, queue.Writer, _ct);
        jobs.Start(dispatch, queue.Writer, _ct);
        Assert.IsTrue(jobs.Holds(dispatch.TaskId));
        Assert.AreEqual(1, jobs.Count);
        jobs.Cancel(new TaskCancel { TaskId = dispatch.TaskId, DispatchToken = "stale" });
        await Task.Delay(150, _ct);
        await ExecuteAsync("UPDATE sys_task SET status='pushed'");
        await jobs.DrainAsync().WaitAsync(TimeSpan.FromSeconds(10), _ct);
        Assert.AreEqual(0, jobs.Count);
        Assert.AreEqual(2, handler.Calls);
        Assert.IsTrue(queue.Reader.TryRead(out var message));
        Assert.AreEqual(task.Token, message?.TaskResult.DispatchToken);
        Assert.AreEqual(valid ? "success" : "run_failed", message?.TaskResult.Status);
        Assert.AreEqual(message?.TaskResult.Status, await ScalarAsync<string>("SELECT status FROM sys_task"));
        Assert.AreEqual(valid ? "success" : "failed", await ScalarAsync<string>("SELECT exec_status FROM data_source"));
        Assert.AreEqual(valid ? 1L : 0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
    }
}
