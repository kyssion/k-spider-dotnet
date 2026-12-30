using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Common;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Execution;
using KSpider.Grpc.Scheduler;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>只替换外站 HTTP 传输。原场景从空队列开始，组合场景额外持锁一条登记的列表待办。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ScheduledRoundsRecoverAcrossServiceRestarts(bool mixed)
    {
        var (rest, grpc) = LoopbackPorts();
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{rest}/api/"),
            Timeout = TimeSpan.FromSeconds(3),
        };
        await new PostgresAdapterCatalog(_connectionString).SynchronizeAsync(_registry.Entries, _ct);
        await AddScheduledAsync("csrc");
        var rule = await AddScheduledAsync("ths");
        // 缩短对账间隔，主机期限仍用数据库时间。独立站点在此期间必须能产出。
        await ExecuteAsync(mixed ? """
            INSERT INTO sys_host_cooldown(host,lease_token,lease_until)
            VALUES ('www.csrc.gov.cn',gen_random_uuid(),now()-interval '1 minute')
            """ : """
            INSERT INTO sys_host_cooldown(host,cooldown_until,last_error)
            VALUES ('www.csrc.gov.cn',clock_timestamp()+interval '20 minutes','来源响应 HTTP 429')
            """);
        var adminArgs = new[] { $"--Admin:Endpoints:RestPort={rest}", $"--Admin:Endpoints:GrpcPort={grpc}",
            "--Admin:Scheduler:TickSeconds=1", "--Admin:Reconciliation:TickSeconds=1",
            "--Admin:Reconciliation:InactivityTimeoutSeconds=2" };
        await using var admin = new TestService("admin", _connectionString, adminArgs);
        await using var processor = new TestService("process", _connectionString, "--watch", "1", "--limit", "5");
        await using var restricted = StartNode("csrc", grpc);
        if (mixed)
        {
            // 先只接入受限节点，另一渠道到期但无匹配节点，不能靠手动建单触发告警。
            await UntilAsync("首轮列表被许可拦下", "SELECT EXISTS(SELECT FROM sys_task WHERE status='run_failed' AND update_time<now()-interval '2 seconds')");
            using var view = JsonDocument.Parse(await http.GetStringAsync("operations", _ct));
            Assert.IsTrue(view.RootElement.GetProperty("alertItems").EnumerateArray().Any(a => a.GetProperty("key").GetString() == "schedule:3"));
            await SeedPendingAsync(rule);
        }
        await using var hold = mixed ? await _db.BeginTransactionAsync(_ct) : null;
        if (hold is not null)
        {
            await ExecuteAsync("SELECT id FROM data_source WHERE channel_id=3 FOR UPDATE");
        }
        await using var healthy = StartNode("ths", grpc);
        if (hold is not null)
        {
            await UntilAsync("健康渠道先完成列表轮，锁定详情不占用任务", "SELECT EXISTS(SELECT FROM sys_task WHERE task_detail->>'channel_id'='3' AND status='success')");
            Assert.AreEqual(0, healthy.DetailCalls);
            await hold.CommitAsync(_ct);
        }

        await UntilAsync("独立站点首次产出", "SELECT count(*)=1 FROM processed_article WHERE status='success'");
        await processor.StopAsync();
        // 观察窗口超过无活动阈值与两个对账节拍，避免只在首次失败的瞬间取样。
        const string frozen = """
            SELECT count(*)=1 AND bool_and(status='run_failed' AND coalesce((extra->>'fail_count')::int,0)=0
                AND update_time < now()-interval '4 seconds') FROM sys_task WHERE task_detail->>'channel_id'='2'
            """;
        await UntilAsync("主机等待期间保留原代次和次数", frozen);
        var original = await ScalarAsync<long>("SELECT id FROM sys_task WHERE task_detail->>'channel_id'='2'");
        var token = await ScalarAsync<string>("SELECT extra->>'dispatch_token' FROM sys_task WHERE task_detail->>'channel_id'='2'");
        Assert.AreEqual(0, restricted.Calls);
        var replay = new { fromId = 1, toId = 1, requestId = Guid.NewGuid() };
        if (mixed)
        {
            // 不读取首次响应的作业编号，重启后只能依赖原请求标识找回同一作业。
            using var lost = await http.PostAsJsonAsync("article-jobs", replay, _ct);
            Assert.AreEqual(HttpStatusCode.Accepted, lost.StatusCode);
        }
        await admin.StopAsync();
        await healthy.DisposeAsync();
        // 原管理端已退出，复用端口重建连接。一个节点保留身份，另一个节点重新注册。
        var restart = Stopwatch.GetTimestamp();
        admin.Start();
        await using var replacement = StartNode("ths", grpc);
        await UntilAsync("新节点继续调度", $"""
            SELECT EXISTS(SELECT FROM sys_task WHERE node_id='{replacement.Id}' AND status='success')
            """);
        Assert.AreEqual(0, restricted.Calls);
        Assert.IsTrue(await ScalarAsync<bool>(frozen));
        Assert.AreEqual(token, await ScalarAsync<string>("SELECT extra->>'dispatch_token' FROM sys_task WHERE task_detail->>'channel_id'='2'"));
        if (mixed)
        {
            using var retry = await http.PostAsJsonAsync("article-jobs", replay, _ct);
            Assert.AreEqual(HttpStatusCode.Accepted, retry.StatusCode);
            using var receipt = JsonDocument.Parse(await retry.Content.ReadAsStringAsync(_ct));
            Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM sys_article_job WHERE kind='replay'"));
            Assert.AreEqual(await ScalarAsync<long>("SELECT id FROM sys_article_job WHERE kind='replay'"), receipt.RootElement.GetProperty("id").GetInt64());
            using var view = JsonDocument.Parse(await http.GetStringAsync("operations", _ct));
            Assert.IsFalse(view.RootElement.GetProperty("alertItems").EnumerateArray().Any(a => a.GetProperty("code").GetString() == "schedule"));
            var review = view.RootElement.GetProperty("hostWaits").EnumerateArray().Single(w =>
                w.GetProperty("host").GetString() == "www.csrc.gov.cn").GetProperty("reviewId").GetGuid();
            using var released = await http.PostAsync($"host-reviews/{review}/resume", null, _ct);
            Assert.AreEqual(HttpStatusCode.NoContent, released.StatusCode);
        }
        else
        {
            // 只推进隔离库的冷却截止时间，不修改调度进度或任务状态。
            await ExecuteAsync("UPDATE sys_host_cooldown SET cooldown_until=now() WHERE host='www.csrc.gov.cn'");
        }
        await UntilAsync("解除阻塞后原任务只重派一次并成功", $"""
            SELECT EXISTS(SELECT FROM sys_task WHERE id={original} AND status='success' AND (extra->>'fail_count')::int=1)
            """);
        await UntilAsync("加工停止期间两个渠道均有详情", "SELECT count(*)=2 FROM data_detail");
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM processed_article"));
        processor.Start();
        if (mixed)
        {
            await UntilAsync("唯一重放作业完成", "SELECT count(*)=1 AND bool_and(status='completed') FROM sys_article_job WHERE kind='replay'");
        }
        await UntilAsync("两个节点均完成多轮采集", """
            SELECT count(*)=2 FROM (SELECT task_detail->>'channel_id' FROM sys_task
              WHERE status='success' GROUP BY 1 HAVING count(*)>=2) rounds
            """);
        // 建单与节点读取渠道之间仍有窗口。先关计划阻止下一轮建单，保持渠道可用，让在途轮次能加载并完成。
        await ExecuteAsync("""
            UPDATE channel SET schedule=jsonb_set(schedule,'{enabled}','false'),update_time=clock_timestamp()
            WHERE schedule @> '{"enabled":true}'
            """);
        const string settled = """
            SELECT NOT EXISTS(SELECT FROM sys_task WHERE status NOT IN ('success','abandoned'))
              AND (SELECT count(*) FROM processed_article a JOIN data_detail d ON d.id=a.detail_id
                  WHERE a.input_update_time=d.update_time AND a.source_url=d.fetch_url
                    AND a.status='success' AND a.title<>'' AND a.body<>'')=2
            """;
        await UntilAsync("所有在途任务结束，文章追平最新详情", settled);
        // 暂停后再次核对，确保没有按旧计划迟到的任务或被覆盖的原文。
        await ExecuteAsync("UPDATE channel SET status='paused',update_time=clock_timestamp()");
        Assert.IsTrue(await ScalarAsync<bool>(settled));
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status<>'success'"));
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT sum((extra->>'added')::int) FROM sys_task"));
        Assert.IsTrue(await ScalarAsync<long>("SELECT sum((extra->>'updated')::int) FROM sys_task WHERE task_detail->>'channel_id'='2'") >= 1);
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT sum(coalesce((extra->>'updated')::int,0)) FROM sys_task WHERE task_detail->>'channel_id'='3'"));
        // 换身份后再次扫描同一列表，不能重复抓取已经成功的详情。
        Assert.AreEqual(1, healthy.DetailCalls + replacement.DetailCalls);
        foreach (var node in new[] { restricted, replacement })
        {
            await using var read = new NpgsqlCommand("SELECT raw FROM data_detail WHERE fetch_url=@url", _db);
            read.Parameters.AddWithValue("url", node.Url);
            CollectionAssert.AreEqual(node.Raw, (byte[])(await read.ExecuteScalarAsync(_ct))!);
        }
        using var articles = JsonDocument.Parse(await http.GetStringAsync("articles", _ct));
        var rows = articles.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.AreEqual(2, rows.Length);
        Assert.IsTrue(rows.All(row => row.GetProperty("inputState").GetString() == "current"));
        Assert.IsTrue(rows.Any(row => row.GetProperty("title").GetString()!.Contains("吴清主席", StringComparison.Ordinal)));
        Assert.IsTrue(rows.Any(row => row.GetProperty("title").GetString()!.Contains("四箭齐发", StringComparison.Ordinal)));
        if (mixed)
        {
            // 包含人工核对的模拟请求及等待第二轮，计时仅用于本次隔离演练。
            Console.WriteLine($"组合演练从管理端重启到对账完成耗时毫秒={Stopwatch.GetElapsedTime(restart).TotalMilliseconds:F0} 待办=0 当前文章={rows.Length}");
        }
    }

    /// <summary>两站各有一篇完整登记详情。覆盖模式按批量限制首篇，追新模式从整个列表容器取首个链接。</summary>
    private async Task<CrawlRule> AddScheduledAsync(string code)
    {
        var preset = RuleTests.Preset(code);
        var rule = preset.Crawl! with { PageUrl = null, MaxPages = 1 };
        if (code == "ths")
        {
            rule = rule with { ItemPath = "div.list-con" };
        }
        await using var insert = new NpgsqlCommand("""
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,write_mode,status,schedule,extra)
            VALUES (1,@code,@source,@detail,@mode,'active','{"enabled":true,"interval_seconds":4}',@extra::jsonb)
            """, _db);
        insert.Parameters.AddWithValue("code", code);
        insert.Parameters.AddWithValue("mode", code == "ths" ? "skip" : "overwrite");
        insert.Parameters.AddWithValue("source", preset.SourceAdapter);
        insert.Parameters.AddWithValue("detail", preset.DetailAdapter);
        insert.Parameters.AddWithValue("extra", JsonSerializer.Serialize(new { crawl = rule }, ChannelExecution.Json));
        await insert.ExecuteNonQueryAsync(_ct);
        return rule;
    }

    /// <summary>用与自动轮次相同的真实响应、键与解析规则准备历史待办，跳过模式不得重复插入。</summary>
    private async Task SeedPendingAsync(CrawlRule rule)
    {
        var page = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "ths_article_list_today.html"));
        var parser = new ChannelBindings(_registry).Rules(RuleTests.Preset("ths").SourceAdapter);
        var item = parser.Read(page, rule, rule.Page(1)).First();
        await using var insert = new NpgsqlCommand("""
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,write_mode,extra,raw,pending_since)
            SELECT id,@key,source_adapter,detail_adapter,write_mode,extra,@raw,now() FROM channel WHERE id=3
            """, _db);
        insert.Parameters.AddWithValue("key", RecordKey.Create("web", 3, item.Address, null));
        insert.Parameters.AddWithValue("raw", item.Raw);
        Assert.AreEqual(1, await insert.ExecuteNonQueryAsync(_ct));
    }

    private async Task UntilAsync(string reason, string sql, int extraSeconds = 0)
    {
        var start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(35 + extraSeconds))
        {
            if (await ScalarAsync<bool>(sql))
            {
                return;
            }
            await Task.Delay(200, _ct);
        }
        var states = await ScalarAsync<string>("SELECT coalesce(string_agg(status||':'||coalesce(extra->>'fail_count','0'),','),'无任务') FROM sys_task");
        Assert.Fail($"超时：{reason}，任务状态及重派次数 {states}");
    }

    private static (int RestPort, int GrpcPort) LoopbackPorts()
    {
        using var rest = new TcpListener(IPAddress.Loopback, 0);
        using var grpc = new TcpListener(IPAddress.Loopback, 0);
        rest.Start();
        grpc.Start();
        return (((IPEndPoint)rest.LocalEndpoint).Port, ((IPEndPoint)grpc.LocalEndpoint).Port);
    }

    /// <summary>每个节点只允许一个主机和两个完整地址。任何意外请求都失败，绝无网络后备路径。</summary>
    private FixtureNode StartNode(string code, int grpc)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var page = RuleTests.Preset(code).Crawl!.Page(1);
        var csrc = code == "csrc";
        var list = File.ReadAllBytes(Path.Combine(root, csrc ? "csrc_policy_list.html" : "ths_article_list_today.html"));
        var raw = File.ReadAllBytes(Path.Combine(root, csrc ? "csrc_policy_detail.html" : "ths_article_detail.html"));
        var url = csrc ? "https://www.csrc.gov.cn/csrc/c106311/c7657131/content.shtml"
            : "https://news.10jqka.com.cn/20260930/c680400243.shtml";
        var detailCalls = 0;
        var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var bytes = request.RequestUri == page ? list
                : request.RequestUri?.AbsoluteUri == url ? raw : throw new InvalidOperationException("未登记的采集地址");
            if (request.RequestUri?.AbsoluteUri == url)
            {
                Interlocked.Increment(ref detailCalls);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });
        var client = new HttpClient(handler);
        var domains = new CrawlDomains([page.Host]);
        var gateway = new HttpGateway(client, TimeProvider.System, domains);
        var node = new CrawlerRegistration(_registry, domains);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var jobs = new NodeJobs(node, _store, engine, NullLogger<NodeJobs>.Instance);
        var channel = AdminChannel.Create($"http://127.0.0.1:{grpc}", null);
        var worker = new CrawlerWorker(new Scheduler.SchedulerClient(channel), node, jobs, NullLogger<CrawlerWorker>.Instance);
        return new FixtureNode(node.NodeId, url, raw, () => Volatile.Read(ref detailCalls), handler, worker, jobs, gateway, client, channel);
    }

    private sealed class FixtureNode(Guid id, string url, byte[] raw, Func<int> detailCalls, ReleaseTests.ResponseHandler handler,
        CrawlerWorker worker, NodeJobs jobs, HttpGateway gateway, HttpClient client, IDisposable channel) : IAsyncDisposable
    {
        private readonly Task _started = worker.StartAsync(CancellationToken.None);
        private bool _disposed;
        internal int Calls => handler.Calls;
        internal int DetailCalls => detailCalls();
        internal Guid Id => id;
        internal string Url => url;
        internal byte[] Raw => raw;

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            await _started;
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
            jobs.Dispose();
            gateway.Dispose();
            client.Dispose();
            channel.Dispose();
        }
    }

    /// <summary>仅向子进程传递本次隔离 schema。发布演练使用已校验的包，单独 Live 使用同配置构建的服务。</summary>
    private sealed class TestService : IAsyncDisposable
    {
        private readonly ProcessStartInfo _start;
        private Process? _child;

        internal TestService(string role, string connection, params string[] args)
        {
            var package = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_PACKAGE");
            var build = new DirectoryInfo(AppContext.BaseDirectory);
            var folder = package is null
                ? Path.GetFullPath(Path.Combine(build.FullName, "../../../../../src", "k-spider-" + role,
                    "bin", build.Parent!.Name, build.Name))
                : Path.Combine(package, role);
            var executable = "k-spider-" + role + (OperatingSystem.IsWindows() ? ".exe" : "");
            _start = new ProcessStartInfo(Path.Combine(folder, executable)) { WorkingDirectory = folder, UseShellExecute = false };
            _start.Environment.Clear();
            foreach (var key in new[] { "PATH", "HOME", "DOTNET_ROOT", "SystemRoot", "TMPDIR", "TEMP" })
            {
                _start.Environment[key] = Environment.GetEnvironmentVariable(key);
            }
            _start.Environment["K_SPIDER__Database__ConnectionString"] = connection;
            _start.Environment["Logging__LogLevel__Default"] = "Warning";
            foreach (var arg in args)
            {
                _start.ArgumentList.Add(arg);
            }
            Start();
        }

        internal void Start() => _child = Process.Start(_start) ?? throw new InvalidOperationException("无法启动测试服务");

        internal async Task StopAsync()
        {
            if (_child is not { } child)
            {
                return;
            }
            _child = null;
            using (child)
            {
                if (!child.HasExited)
                {
                    child.Kill();
                }
                await child.WaitForExitAsync();
            }
        }

        public async ValueTask DisposeAsync() => await StopAsync();
    }
}
