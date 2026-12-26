using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    // 普通 Live 只跑小样本。长测须从私有实例入口启动，不能误将大批数据送入共享联调库。
    private sealed record Load(int Rows, int Rate, int Limit, int Seconds, int Outage, string Sample = "csrc",
        string? TrialSocket = null, int Watch = 1, int ReplayEvery = 4)
    {
        internal int StopAt => Outage > 0 ? 6 : -1;
        internal int Duration => Seconds + (Outage > 0 ? StopAt + Outage : 0);
        internal int History => Duration * Rate / 5;
        internal string[] Sources => Sample switch
        {
            "mixed" or "mixed-concurrent" => ["csrc", "ths", "stats"],
            "corpus" => ["csrc", "ths", "stats", "sina", "nbd", "sina-rich"],
            _ => [Sample],
        };

        internal static Load Read(string connection)
        {
            if (Environment.GetEnvironmentVariable("K_SPIDER_CAPACITY") is not { } value)
            {
                return new Load(100, 5, 100, 4, 2);
            }
            var db = new NpgsqlConnectionStringBuilder(connection);
            Assert.IsTrue(db.Host?.StartsWith("/tmp/k-spider-capacity.", StringComparison.Ordinal) == true &&
                db.Username == "load_test" && db.Database == "postgres");
            var values = value.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray();
            Assert.IsTrue(values.Length is 5 or 7);
            var sample = Environment.GetEnvironmentVariable("K_SPIDER_CAPACITY_SAMPLE") ?? "csrc";
            Assert.IsTrue(sample is "csrc" or "ths" or "stats" or "mixed" or "mixed-concurrent" or "corpus" or "sina" or "nbd" or "sina-rich");
            var socket = Environment.GetEnvironmentVariable("K_SPIDER_CAPACITY_GIN");
            if (socket is not null)
            {
                Assert.AreEqual(db.Host, socket, "检索索引试验只接受本次临时套接字");
            }
            var load = new Load(values[0], values[1], values[2], values[3], values[4], sample, socket,
                values.Length == 7 ? values[5] : 1, values.Length == 7 ? values[6] : 4);
            Assert.IsTrue(load is
            {
                Rows: >= 100 and <= 300000, Rate: >= 1 and <= 200, Limit: >= 20 and <= 1000,
                Seconds: >= 4 and <= 180, Outage: >= 0 and <= 15,
                Watch: >= 1 and <= 30, ReplayEvery: >= 1 and <= 180
            } && (load.Rate < 5 || load.Rate % 5 == 0) && load.Duration * load.Rate % 5 == 0 &&
                (load.Duration - 1) / load.ReplayEvery < 100 &&
                // 各来源独立建轮，最繁忙的一轮还要计入预热首篇。
                (load.History + load.Sources.Length - 1) / load.Sources.Length * 4 + 1 <= ChannelRound.ScanLimit,
                "请核对容量演练参数范围及单轮追新上限");
            return load;
        }
    }

    // 每个来源独立领取，历史队列不能误拿同名的追新链接。
    private sealed record StreamInput(string Name, Listing Item, byte[] Raw, ChannelRound Fresh, ChannelRound History,
        int Groups, int Expired);

    /// <summary>轮次、周期加工与管理接口共用本用例的空 schema。耗时作为测量值，正确性单独断言。</summary>
    [TestMethod]
    public async Task MixedLoadRecoversAndBalances()
    {
        var load = Load.Read(_connectionString);
        await MeasureAsync(load);
        // 服务全部退出后再测量，排除心跳和巡检跨越备份边界的影响。
        if (Environment.GetEnvironmentVariable("K_SPIDER_STORAGE_SOCKET") is { } socket)
        {
            await MeasureStorageAsync(load, socket);
        }
    }

    /// <summary>故意不整除来源数，核对尾组、重放闭区间和到期预览的分配。</summary>
    [TestMethod]
    public Task MultipleSourcesBalanceAcrossChannels() => MeasureAsync(new Load(101, 10, 150, 5, 0, "mixed"));

    /// <summary>三条独立投递链共用绝对时钟。末组只落在首个来源，仍逐渠道核对追新和回填。</summary>
    [TestMethod]
    public Task ConcurrentSourcesKeepTotalRate() => MeasureAsync(new Load(101, 10, 150, 5, 0, "mixed-concurrent"));

    /// <summary>逐个核对六篇原文及各类字面查询，覆盖同一站点的两个独立渠道。</summary>
    [TestMethod]
    public Task RegisteredCorpusBalancesByKeyword() => MeasureAsync(new Load(101, 10, 100, 6, 0, "corpus"));

    /// <summary>按条投递时总共只有两组，第三个渠道没有新增，仍应核对其存量并完成所有重放。</summary>
    [TestMethod]
    public Task SparseInputBalancesEmptyChannels() =>
        MeasureAsync(new Load(101, 2, 100, 5, 0, "mixed-concurrent", Watch: 2, ReplayEvery: 3));

    // 词表固定轮转。零命中、常见字、短词、长词、低频双字和字面通配符各占一档。
    private static readonly string[] Keywords = ["未收录长检索词", "中", "市场", "统计局", "美光", "%"];

    private async Task MeasureAsync(Load load)
    {
        // 联调夹具默认每次新建物理连接。恢复服务通常使用的池化，仍隔离到本用例的 search_path。
        var connection = new NpgsqlConnectionStringBuilder(_connectionString) { Pooling = true }.ConnectionString;
        var store = new RoundRepository(connection);
        var names = load.Sources;
        var inputs = new List<StreamInput>();
        for (var i = 0; i < names.Length; i++)
        {
            var (item, raw) = await PrepareSampleAsync(names[i], i);
            var fresh = await StartLoadRoundAsync(store, i * 2 + 1);
            var history = await StartLoadRoundAsync(store, i * 2 + 2);
            await store.SaveListAsync(fresh, "web", [item], _ct);
            await SaveSampleAsync(store, fresh, item.Address, raw);
            // 第 n 篇存量分给 (n-1) % 来源数，复制的存量中每第 4 篇到期。独立计算各渠道的预期影响。
            var expired = Enumerable.Range(1, load.Rows / 4).Count(n => n * 4 > names.Length && (n * 4 - 1) % names.Length == i);
            inputs.Add(new StreamInput(names[i], item, raw, fresh, history,
                (load.History + names.Length - 1 - i) / names.Length, expired));
        }
        await using var worker = new TestService("process", connection, "--watch", load.Watch.ToString(CultureInfo.InvariantCulture), "--limit",
            load.Limit.ToString(CultureInfo.InvariantCulture));
        await UntilAsync("登记样文加工", $"SELECT count(*)={inputs.Count} FROM processed_article WHERE status='success'");
        await SeedArticlesAsync(load.Rows, inputs.Count);
        if (load.TrialSocket is { } socket)
        {
            await BuildTrialIndexesAsync(socket);
        }
        foreach (var input in inputs)
        {
            if (input.Groups > 0)
            {
                await AddSamplesAsync(store, input.History, input.Item, 1, input.Groups);
            }
        }
        await ExecuteAsync("ANALYZE data_source; ANALYZE data_detail; ANALYZE processed_article");

        var (rest, grpc) = LoopbackPorts();
        await using var admin = new TestService("admin", connection, $"--Admin:Endpoints:RestPort={rest}",
            $"--Admin:Endpoints:GrpcPort={grpc}", "--Admin:Monitoring:IntervalSeconds=2");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{rest}/api/"),
            Timeout = TimeSpan.FromSeconds(15),
        };
        await UntilAsync("后台巡检采样", "SELECT EXISTS(SELECT FROM sys_monitor_sample)");
        await ReadLoadAsync(http, inputs);
        var before = await StorageAsync();
        var initialCycle = await ScalarAsync<long>("SELECT max(id) FROM sys_article_job WHERE kind='incremental'");
        var wal = await WalAsync();
        // 部分系统休眠期间单调计时暂停，数据库提交时间仍按墙钟推进。两者分离会制造虚假的低吞吐。
        var started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        long clockDrift = 0;
        void CheckClock()
        {
            var offset = (long)(DateTimeOffset.UtcNow - started).TotalMilliseconds - watch.ElapsedMilliseconds;
            clockDrift = Math.Max(clockDrift, Math.Abs(offset));
            Assert.IsTrue(clockDrift < 1000, $"墙钟与单调计时偏差 {clockDrift} 毫秒，请在连续运行的主机上复测");
        }
        var reads = new List<Task<Reading>>();
        var samples = new List<Snapshot>();
        long restart = 0;
        var replayCount = 0;
        // 投递按固定时刻推进，接口请求异步重叠。独立统计实际入库，不能把投递器自身迟到误作加工饱和。
        var feed = FeedAsync(store, inputs, load, watch);
        try
        {
            for (var second = 0; second < load.Duration; second++)
            {
                await PaceAsync(watch, second * 1000);
                if (second == load.StopAt)
                {
                    await worker.StopAsync();
                }
                if (load.Outage > 0 && second == load.StopAt + load.Outage)
                {
                    restart = watch.ElapsedMilliseconds;
                    worker.Start();
                }
                if (second % load.ReplayEvery == 0)
                {
                    using var receipt = await http.PostAsJsonAsync("article-jobs",
                        new { fromId = 1, toId = 20, requestId = Guid.NewGuid() }, _ct);
                    Assert.AreEqual(HttpStatusCode.Accepted, receipt.StatusCode);
                    replayCount++;
                }
                var word = load.Sample == "corpus" ? Keywords[second % Keywords.Length] : "absent-m21";
                reads.Add(ReadLoadAsync(http, inputs, word));
                await PaceAsync(watch, (second + 1) * 1000 - 40);
                samples.Add(await SampleAsync(load.Rows, watch));
                CheckClock();
            }
        }
        finally
        {
            await Task.WhenAll(reads.Cast<Task>().Append(feed));
        }
        var lag = await feed;
        var latencies = await Task.WhenAll(reads);
        // 独立保留两种迟到的峰值，即使本轮无效，也能看出偏差来自投递还是采样。
        var samplingLag = samples.Select((sample, i) => sample.Ms - ((i + 1) * 1000 - 40)).Max();
        Assert.IsTrue(lag < 1000 && samplingLag < 1000,
            $"投递最大迟到 {lag} 毫秒，采样最大迟到 {samplingLag} 毫秒，有一项达到一秒，不能据此估计服务吞吐");
        if (restart != 0)
        {
            var offline = samples.GetRange(load.StopAt, load.Outage);
            Assert.AreEqual(1, offline.Select(s => s.Cycle).Distinct().Count(), "停机期间不应新增加工心跳");
            Assert.IsTrue(offline[^1].Pending > 0);
            Assert.IsTrue(samples[^1].Cycle > offline[^1].Cycle, "恢复后应在投递期间继续加工");
        }
        var expected = load.Rows + load.Duration * load.Rate;
        foreach (var input in inputs)
        {
            Assert.AreEqual(1, await store.FinishAsync(input.Fresh.Dispatch, null, _ct));
            Assert.AreEqual(1, await store.FinishAsync(input.History.Dispatch, null, _ct));
        }
        // 与持续投递下的恢复时间分开，停写后必须能核对每条原文和所有重放。
        // 默认时限保持不变。慢轮询档另外容纳四次唤醒，超过预算的积压按失败处理。
        await UntilAsync("停写后文章与重放全部完成", $"""
            SELECT (SELECT count(*) FROM processed_article)={expected}
                AND NOT EXISTS(SELECT FROM sys_article_job WHERE kind='replay' AND status<>'completed')
            """, load.Watch == 1 ? 0 : 4 * load.Watch);
        CheckClock();
        var drain = Math.Max(0, watch.ElapsedMilliseconds - load.Duration * 1000);
        Console.WriteLine($"墙钟最大偏差毫秒 {clockDrift}");
        var walBytes = await WalAsync() - wal;
        var after = await StorageAsync();
        if (load.Sample == "corpus")
        {
            await CheckKeywordsAsync(http, inputs, latencies);
            await CheckProvenanceAsync(http, inputs);
        }
        // 只用新增详情及对应加工结果的实际提交时间。共享库未开启提交时间时不作估算。
        var tracking = await ScalarAsync<bool>("SELECT current_setting('track_commit_timestamp')='on'");
        var freshness = tracking ? await ScalarAsync<long>($"""
            SELECT percentile_disc(0.95) WITHIN GROUP (ORDER BY
                (extract(epoch FROM pg_xact_commit_timestamp(a.xmin)-pg_xact_commit_timestamp(d.xmin))*1000)::bigint)
            FROM data_detail d JOIN processed_article a ON a.detail_id=d.id WHERE d.id>{load.Rows}
            """) : -1;
        await CheckLoadAsync(load, inputs, expected, replayCount);
        PrintLoad(load, inputs, samples, latencies, before, after, restart, drain, lag, initialCycle, walBytes, freshness);
    }

    /// <summary>只在容量脚本新建的私有实例试建索引。建库与存量构建均排除在持续投递窗口之外。</summary>
    private async Task BuildTrialIndexesAsync(string socket)
    {
        // 普通 Live 也有独立 schema，不能只靠 schema 名或环境变量判断能否创建数据库级扩展。
        await using var guard = new NpgsqlCommand("""
            SELECT inet_server_addr() IS NULL AND current_database()='postgres' AND current_user='load_test'
                AND current_setting('listen_addresses')=''
                AND current_setting('unix_socket_directories')=@socket
                AND current_setting('k_spider.trial_socket',true)=@socket
                AND current_schema()=@schema
            """, _db);
        guard.Parameters.AddWithValue("socket", socket);
        guard.Parameters.AddWithValue("schema", _schema);
        Assert.IsTrue(await guard.ExecuteScalarAsync(_ct) is true, "拒绝在容量脚本之外创建检索索引");

        // 在当前测试 schema 内创建扩展和索引。扩展缺失、已存在或建索引失败都必须使本档失败。
        await ExecuteAsync("CREATE EXTENSION pg_trgm");
        async Task<long> BuildAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, _db) { CommandTimeout = 600 };
            var clock = Stopwatch.StartNew();
            await command.ExecuteNonQueryAsync(_ct);
            return clock.ElapsedMilliseconds;
        }
        var titleMs = await BuildAsync("""
            CREATE INDEX trial_title ON processed_article USING gin (lower(title) COLLATE "C" gin_trgm_ops)
            """);
        var bodyMs = await BuildAsync("""
            CREATE INDEX trial_body ON processed_article USING gin (lower(body) COLLATE "C" gin_trgm_ops)
            """);
        var titleBytes = await ScalarAsync<long>("SELECT pg_relation_size('trial_title')");
        var bodyBytes = await ScalarAsync<long>("SELECT pg_relation_size('trial_body')");
        var ctype = await ScalarAsync<string>("SELECT datctype FROM pg_database WHERE datname=current_database()");
        var chinese = await ScalarAsync<int>("SELECT cardinality(show_trgm('中国经济'))");
        Console.WriteLine("隔离检索索引就绪 " + JsonSerializer.Serialize(new
        {
            Ctype = ctype,
            ChineseTrigrams = chinese,
            TitleMs = titleMs,
            BodyMs = bodyMs,
            TitleBytes = titleBytes,
            BodyBytes = bodyBytes,
        }));
    }

    /// <summary>每个代号对应同一篇登记列表项和完整正文。禁止按目标长度裁切 HTML 或拼接段落。</summary>
    private async Task<(Listing Item, byte[] Raw)> PrepareSampleAsync(string sample, int index)
    {
        var (file, source, detail, expected) = sample switch
        {
            "csrc" => ("csrc_policy", "csrc.news.list", "web.html.detail", "c7657131/content.shtml"),
            "ths" => ("ths_article", "ths.today.list", "web.html.detail", "c680400243.shtml"),
            "stats" => ("stats_policy", "stats.zxfb.list", "stats.zxfb.detail", "t20260930_1965449.html"),
            "sina" => ("sina_article", "web.json.list", "web.html.detail", "doc-initmeav9622448.shtml"),
            "sina-rich" => ("sina_article", "web.json.list", "web.html.detail", "doc-initmeau2811260.shtml"),
            "nbd" => ("nbd_article", "web.html.list", "web.html.detail", "4595080.html"),
            _ => throw new ArgumentOutOfRangeException(nameof(sample)),
        };
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var page = File.ReadAllBytes(Path.Combine(root, sample switch
        {
            "ths" => "ths_article_list_today.html",
            "sina" or "sina-rich" => "sina_article_roll_page1.json",
            "nbd" => "nbd_article_list_toutiao.html",
            _ => file + "_list.html",
        }));
        var item = sample == "stats" ? new ReleaseParser().ReadList(page)[0] : ReadRule();
        Listing ReadRule()
        {
            var rule = RuleTests.Preset(sample == "sina-rich" ? "sina" : sample).Crawl!;
            var list = new ChannelBindings(_registry).Rules(source).Read(page, rule, rule.Page(1));
            return sample is "sina" or "sina-rich" or "nbd"
                ? list.First(x => x.Address.AbsolutePath.EndsWith(expected, StringComparison.Ordinal))
                : list.First();
        }
        Assert.IsTrue(item.Address.AbsolutePath.EndsWith(expected, StringComparison.Ordinal));
        await using var command = new NpgsqlCommand("""
            UPDATE channel SET source_adapter=@source,detail_adapter=@detail,retention_days=7
            WHERE @index=0 AND id=1;
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,write_mode,retention_days)
            SELECT 1,@name,@source,@detail,'skip',7 WHERE @index>0;
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,write_mode)
            VALUES (1,'历史回填-'||@name,@source,@detail,'skip')
            """, _db);
        command.Parameters.AddWithValue("name", sample);
        command.Parameters.AddWithValue("index", index);
        command.Parameters.AddWithValue("source", source);
        command.Parameters.AddWithValue("detail", detail);
        await command.ExecuteNonQueryAsync(_ct);
        return (item, File.ReadAllBytes(Path.Combine(root, sample == "sina-rich" ? "sina_article_detail_rich.html" : file + "_detail.html")));
    }

    /// <summary>使用不同渠道保留各自领取顺序，来源许可和外部传输不参与本机存储测量。</summary>
    private async Task<ChannelRound> StartLoadRoundAsync(RoundRepository store, int channel)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (@node,'channel_round',jsonb_build_object('channel_id',@channel,'round_type','list','batch_limit',10000),
                'pushed','{"dispatch_token":"initial"}') RETURNING id
            """, _db);
        command.Parameters.AddWithValue("node", _node.NodeId);
        command.Parameters.AddWithValue("channel", channel);
        var task = new Dispatch((long)(await command.ExecuteScalarAsync(_ct))!, _node.NodeId, "initial");
        Assert.IsTrue(await store.ClaimAsync(task, _ct));
        return await store.LoadAsync(task, _ct);
    }

    // 各自从真实加工出的首篇复制。固定插入顺序，最早二十个编号的重放也覆盖全部来源。
    private async Task SeedArticlesAsync(int rows, int sources, bool spreadDates = false)
    {
        // 检索大库分批装载，避免整库原文复制挤在同一条语句中。每批只能引用首组母本，不能把前批当作新来源。
        // 仅检索对照按每组原文轮换东八区日期，留出十组缺时间。普通混跑仍复制为未重放旧文。
        await using var command = new NpgsqlCommand("""
            WITH s AS (
                INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,write_mode,exec_status,raw,create_time)
                SELECT channel_id,'seed-'||n,adapter,detail_adapter,'skip','success',raw,
                    now()-CASE WHEN n%4=0 THEN interval '8 days' ELSE interval '0' END
                FROM generate_series(@first,@last) n JOIN data_source ON id=(n-1)%@sources+1
                ORDER BY n RETURNING id,record_key,channel_id
            ), d AS (
                INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,write_mode)
                SELECT s.channel_id,s.id,s.record_key,t.fetch_url,t.adapter,t.raw,'skip'
                FROM s JOIN data_detail t ON t.id=(s.channel_id+1)/2 AND t.channel_id=s.channel_id ORDER BY s.id
                RETURNING id,update_time,fetch_url,channel_id
            )
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,published_at)
            SELECT d.id,d.update_time,a.parser_code,a.parser_version,d.fetch_url,a.title,a.body,'success',
                CASE WHEN @spread AND (d.id-1)/@sources%100<90 THEN
                    timestamptz '2026-01-01 00:00+08'+((d.id-1)/@sources%100)*interval '24 hours' END
            FROM d JOIN processed_article a ON a.detail_id=(d.channel_id+1)/2 ORDER BY d.id
            """, _db) { CommandTimeout = spreadDates ? 300 : 120 };
        command.Parameters.AddWithValue("spread", spreadDates);
        command.Parameters.AddWithValue("sources", sources);
        var first = command.Parameters.AddWithValue("first", sources + 1);
        var last = command.Parameters.AddWithValue("last", rows);
        var batch = spreadDates ? 30000 : rows;
        for (var start = sources + 1; start <= rows; start += batch)
        {
            var end = Math.Min(start + batch - 1, rows);
            first.Value = start;
            last.Value = end;
            Assert.AreEqual(end - start + 1, await command.ExecuteNonQueryAsync(_ct));
        }
    }

    private async Task AddSamplesAsync(RoundRepository store, ChannelRound round, Listing item, int first, int count)
    {
        // 只给规范链接加序号以区分测试键，原始列表条目与响应字节保留登记样本。
        var list = Enumerable.Range(first, count).Select(n => item with
        {
            Address = new Uri(item.Address, FormattableString.Invariant($"?sample={n}")),
        }).ToArray();
        Assert.AreEqual(count, await store.SaveListAsync(round, "web", list, _ct));
    }

    private async Task SaveSampleAsync(RoundRepository store, ChannelRound round, Uri url, byte[] raw)
    {
        var source = await store.TakeAsync(round, _ct);
        Assert.IsNotNull(source);
        Assert.IsTrue(await store.SaveDetailAsync(round.Dispatch, source, url, raw, _ct));
    }

    private static async Task PaceAsync(Stopwatch watch, int target)
    {
        if (target > watch.ElapsedMilliseconds)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, target - watch.ElapsedMilliseconds)));
        }
    }

    private async Task<long> FeedAsync(RoundRepository store, List<StreamInput> inputs, Load load, Stopwatch watch)
    {
        // 单链保留旧基线。并发档只拆开不同渠道，同一轮仍串行领取，慢来源不能拖住其他链。
        var writers = load.Sample is "mixed-concurrent" or "corpus" ? inputs.Count : 1;
        var lags = await Task.WhenAll(Enumerable.Range(0, writers).Select(first =>
            FeedGroupsAsync(store, inputs, load, watch, first, writers)));
        return lags.Max();
    }

    private async Task<long> FeedGroupsAsync(RoundRepository store, List<StreamInput> inputs, Load load, Stopwatch watch,
        int first, int stride)
    {
        long lag = 0;
        // 按全局组号分配四条新发现、一条历史待办。每组仍在原定下一组时刻验收，不能按并发数放宽。
        for (var i = first; i < load.History; i += stride)
        {
            await PaceAsync(watch, i * 5000 / load.Rate);
            var input = inputs[i % inputs.Count];
            await AddSamplesAsync(store, input.Fresh, input.Item, i / inputs.Count * 4 + 1, 4);
            for (var j = 0; j < 5; j++)
            {
                // 低速时若整组瞬间投递会高估队龄，每条按预定绝对时刻独立核对迟到。
                var target = (i * 5 + j) * 1000 / load.Rate;
                if (load.Rate < 5)
                {
                    await PaceAsync(watch, target);
                }
                await SaveSampleAsync(store, j == 4 ? input.History : input.Fresh, input.Item.Address, input.Raw);
                if (load.Rate < 5)
                {
                    lag = Math.Max(lag, watch.ElapsedMilliseconds - target);
                }
            }
            lag = Math.Max(lag, watch.ElapsedMilliseconds - (i + 1) * 5000 / load.Rate);
        }
        return lag;
    }

    /// <summary>按墙钟对照成功详情和增量结果，停机期间仍采样，不沿用停机前的心跳。</summary>
    private sealed record Snapshot(long Ms, long Arrived, long Pending, long AgeMs, long Replays, long Cycle, long Batch,
        long Remaining, long HeartbeatMs, long? TransactionMs, long? CommitMs);

    private async Task<Snapshot> SampleAsync(int rows, Stopwatch watch)
    {
        await using var command = new NpgsqlCommand("""
            SELECT count(*),count(*) FILTER(WHERE a.id IS NULL),
                coalesce(extract(epoch FROM now()-min(d.update_time) FILTER(WHERE a.id IS NULL))*1000,0)::bigint,
                (SELECT count(*) FROM sys_article_job WHERE kind='replay' AND status<>'completed'),
                j.id,j.succeeded,j.pending_count,(extract(epoch FROM j.update_time)*1000)::bigint,j.elapsed_ms,
                (extract(epoch FROM j.committed)*1000)::bigint
            FROM data_detail d LEFT JOIN processed_article a ON a.detail_id=d.id
            CROSS JOIN (
                SELECT id,succeeded,pending_count,update_time,
                    CASE WHEN current_setting('track_commit_timestamp')='on'
                        THEN (extract(epoch FROM pg_xact_commit_timestamp(xmin)-create_time)*1000)::bigint END AS elapsed_ms,
                    CASE WHEN current_setting('track_commit_timestamp')='on'
                        THEN pg_xact_commit_timestamp(xmin) END AS committed
                FROM sys_article_job WHERE kind='incremental' ORDER BY id DESC LIMIT 1
            ) j
            WHERE d.id>@rows GROUP BY j.id,j.succeeded,j.pending_count,j.update_time,j.elapsed_ms,j.committed
            """, _db);
        command.Parameters.AddWithValue("rows", rows);
        var at = watch.ElapsedMilliseconds;
        await using var reader = await command.ExecuteReaderAsync(_ct);
        Assert.IsTrue(await reader.ReadAsync(_ct));
        return new Snapshot(at, reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
            reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7),
            reader.IsDBNull(8) ? null : reader.GetInt64(8), reader.IsDBNull(9) ? null : reader.GetInt64(9));
    }

    private sealed record Reading(string Word, long Search, long Operations, long Total);

    private async Task<Reading> ReadLoadAsync(HttpClient http, List<StreamInput> inputs, string word = "absent-m21")
    {
        // 两个独立读者同时发起。无命中仍需全文检索及精确总数，巡检同时核对只读到期影响。
        long total = 0;
        var watch = Stopwatch.StartNew();
        async Task<long> ReadAsync(string path)
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync(path, _ct));
            var ms = watch.ElapsedMilliseconds;
            if (path == "operations")
            {
                foreach (var input in inputs)
                {
                    var channel = doc.RootElement.GetProperty("channels").EnumerateArray().Single(c =>
                        c.GetProperty("channelId").GetInt64() == input.Fresh.ChannelId);
                    foreach (var key in new[] { "expiredSources", "affectedDetails", "affectedArticles" })
                    {
                        Assert.AreEqual(input.Expired, channel.GetProperty(key).GetInt32(), key);
                    }
                }
            }
            else
            {
                total = doc.RootElement.GetProperty("total").GetInt64();
                if (word is "absent-m21" or "未收录长检索词")
                {
                    Assert.AreEqual(0L, total);
                }
                else
                {
                    Assert.IsTrue(total > 0, word);
                }
                Assert.AreEqual((int)Math.Min(20, total), doc.RootElement.GetProperty("items").GetArrayLength(), word);
            }
            return ms;
        }
        var pair = await Task.WhenAll(ReadAsync("articles?pageSize=20&q=" + Uri.EscapeDataString(word)), ReadAsync("operations"));
        return new Reading(word, pair[0], pair[1], total);
    }

    // 停写后用独立字面子串查询核对每个词的精确总数。计时只统计带载请求。
    private async Task CheckKeywordsAsync(HttpClient http, List<StreamInput> inputs, Reading[] readings)
    {
        foreach (var word in Keywords)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM processed_article WHERE strpos(lower(title),lower(@q))>0 OR strpos(lower(body),lower(@q))>0
                """, _db);
            command.Parameters.AddWithValue("q", word);
            var read = await ReadLoadAsync(http, inputs, word);
            Assert.AreEqual((long)(await command.ExecuteScalarAsync(_ct))!, read.Total, word);
            var times = readings.Where(x => x.Word == word).Select(x => x.Search).Order().ToArray();
            if (times.Length > 0)
            {
                Console.WriteLine($"检索核对 {word} 终值={read.Total} 次数={times.Length} P95毫秒={times[(int)Math.Ceiling(times.Length * 0.95) - 1]}");
            }
        }
    }

    /// <summary>从带渠道筛选的检索结果逐篇进入文章和原文，防止重复造数掩盖跨渠道串稿。</summary>
    private async Task CheckProvenanceAsync(HttpClient http, List<StreamInput> inputs)
    {
        foreach (var input in inputs)
        {
            var word = input.Name switch
            {
                "csrc" => "吴清",
                "ths" => "四箭齐发",
                "stats" => "采购经理",
                "sina" => "美光",
                "sina-rich" => "奥多比",
                "nbd" => "动力电池",
                _ => throw new InvalidOperationException("尚未登记阅读核对词"),
            };
            var path = $"articles?pageSize=1&channelId={input.Fresh.ChannelId}&q={Uri.EscapeDataString(word)}";
            var page = await http.GetFromJsonAsync<JsonElement>(path, _ct);
            var item = page.GetProperty("items").EnumerateArray().Single();
            var id = item.GetProperty("id").GetInt64();
            var article = await http.GetFromJsonAsync<JsonElement>($"articles/{id}", _ct);
            Assert.AreEqual(input.Fresh.ChannelId, article.GetProperty("channelId").GetInt64());
            Assert.AreEqual("current", article.GetProperty("inputState").GetString());
            Assert.Contains(word, article.GetProperty("title").GetString()!);
            Assert.AreEqual(item.GetProperty("title").GetString(), article.GetProperty("title").GetString());
            Assert.AreEqual(input.Item.Address.AbsoluteUri, article.GetProperty("sourceUrl").GetString());
            Assert.AreEqual(await ScalarAsync<string>($"SELECT body FROM processed_article WHERE id={id}"),
                article.GetProperty("body").GetString());
            var detail = article.GetProperty("detailId").GetInt64();
            var raw = await http.GetFromJsonAsync<JsonElement>($"raw-data/details/{detail}", _ct);
            Assert.AreEqual(article.GetProperty("sourceId").GetInt64(), raw.GetProperty("sourceId").GetInt64());
            Assert.AreEqual(input.Item.Address.AbsoluteUri, raw.GetProperty("fetchUrl").GetString());
            CollectionAssert.AreEqual(input.Raw, raw.GetProperty("rawBase64").GetBytesFromBase64());
        }
        // 旧版新浪推广语不能再从标题或正文中搜出，原文的逐字节比对在上面完成。
        var noise = await http.GetFromJsonAsync<JsonElement>("articles?q=" + Uri.EscapeDataString("尽在新浪财经APP"), _ct);
        Assert.AreEqual(0L, noise.GetProperty("total").GetInt64());
    }

    // 插入位置是整个实例的计数器。只在独立容量脚本下计量，排除建库、复制存量和建索引。
    private async Task<long?> WalAsync()
    {
        if (Environment.GetEnvironmentVariable("K_SPIDER_CAPACITY") is null)
        {
            return null;
        }
        return await ScalarAsync<long>("SELECT pg_wal_lsn_diff(pg_current_wal_insert_lsn(),'0/0')::bigint");
    }

    private Task<long> StorageAsync() => ScalarAsync<long>("""
        SELECT sum(pg_total_relation_size(oid))::bigint FROM pg_class
        WHERE relnamespace=current_schema()::regnamespace AND relkind='r'
        """);

    private async Task CheckLoadAsync(Load load, List<StreamInput> inputs, int expected, int replays)
    {
        Assert.AreEqual((long)expected, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual((long)expected, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='success'"));
        Assert.AreEqual(load.History, inputs.Sum(input => input.Groups));
        for (var i = 0; i < inputs.Count; i++)
        {
            var input = inputs[i];
            var existing = (load.Rows + inputs.Count - 1 - i) / inputs.Count;
            Assert.AreEqual((long)input.Groups, await ScalarAsync<long>(
                $"SELECT count(*) FROM data_detail WHERE channel_id={input.History.ChannelId}"));
            Assert.AreEqual(existing + 4L * input.Groups, await ScalarAsync<long>(
                $"SELECT count(*) FROM data_detail WHERE channel_id={input.Fresh.ChannelId}"));
        }
        Assert.AreEqual((long)expected, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual((long)expected, await ScalarAsync<long>("""
            SELECT count(*) FROM data_detail d JOIN processed_article a ON a.detail_id=d.id
            JOIN processed_article original ON original.detail_id=(d.channel_id+1)/2
            WHERE a.status='success' AND a.input_update_time=d.update_time AND a.source_url=d.fetch_url
                AND a.source_url=original.source_url
                AND a.parser_code=original.parser_code AND a.parser_version=original.parser_version
                AND a.title=original.title AND a.body=original.body AND a.body<>''
            """));
        Assert.AreEqual((long)replays, await ScalarAsync<long>("""
            SELECT count(*) FROM sys_article_job WHERE kind='replay' AND status='completed'
                AND succeeded=20 AND failed=0 AND skipped=0 AND storage_failures=0
            """));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT NOT EXISTS(SELECT FROM sys_article_fault) AND NOT EXISTS(SELECT FROM sys_detail_fault)
                AND NOT EXISTS(SELECT FROM sys_article_job WHERE failed>0 OR status<>'completed')
            """));
    }

    // 当且仅当连续两个不同的重启后加工批次留有余量、重放追平、待办回落至正常一轮内，才记作带载恢复。
    private static long? RecoveryMs(Load load, List<Snapshot> samples, long restart)
    {
        if (restart == 0)
        {
            return null;
        }
        var index = load.StopAt + load.Outage;
        var last = samples[index - 1].Cycle;
        var healthy = 0;
        foreach (var sample in samples.Skip(index))
        {
            if (sample.Cycle == last)
            {
                continue;
            }
            last = sample.Cycle;
            healthy = sample.Batch > 0 && sample.Batch < load.Limit && sample.Replays == 0 &&
                sample.Pending <= load.Limit && sample.AgeMs <= 2000 ? healthy + 1 : 0;
            if (healthy >= 2)
            {
                return sample.Ms - restart;
            }
        }
        return null;
    }

    private static void PrintLoad(Load load, List<StreamInput> inputs, List<Snapshot> samples, Reading[] latencies,
        long before, long after, long restart, long drain, long lag, long initialCycle, long? walBytes, long freshness)
    {
        static long P95(IEnumerable<long> values) => values.Order().ElementAt((int)Math.Ceiling(values.Count() * 0.95) - 1);
        var window = samples.TakeLast(load.Seconds).ToArray();
        var end = window[^1];
        // 只比较完整加工周期，去掉首个不完整批次。进程重启瞬间的旧心跳也不作为吞吐起点。
        var cycles = window.Where(s => s.Cycle > (restart == 0 ? initialCycle : samples[load.StopAt + load.Outage - 1].Cycle))
            .DistinctBy(s => s.Cycle).ToArray();
        // 增量记录的创建时刻是事务起点，提交时刻取自同一行的 xmin。只测有产出的事务，不能等同于行锁时长。
        var transactions = cycles.Where(s => s.Batch > 0 && s.TransactionMs.HasValue).Select(s => s.TransactionMs!.Value).ToArray();
        // update_time 在心跳语句起点采集，离提交还有复核和历史清理。跨停机的旧心跳不参与相邻间隔。
        var delays = cycles.Where(s => s.CommitMs.HasValue).Select(s => s.CommitMs!.Value - s.HeartbeatMs).ToArray();
        var intervals = cycles.Zip(cycles.Skip(1), (a, b) => b.CommitMs - a.CommitMs)
            .Where(ms => ms.HasValue).Select(ms => ms!.Value).ToArray();
        var elapsed = cycles.Length < 2 ? 0 : cycles[^1].HeartbeatMs - cycles[0].HeartbeatMs;
        double? throughput = elapsed > 0 ? Math.Round(cycles.Skip(1).Sum(s => s.Batch) * 1000d / elapsed, 2) : null;
        // 三等分观察不同批次的变化趋势。极短的联调样本不推算临界点。
        var thirds = cycles.Length < 3 ? null : Enumerable.Range(0, 3).Select(i =>
            Math.Round(cycles[(i * cycles.Length / 3)..((i + 1) * cycles.Length / 3)].Average(s => s.Remaining), 1));
        Console.WriteLine("每秒采样 " + JsonSerializer.Serialize(samples));
        Console.WriteLine("接口耗时毫秒 " + JsonSerializer.Serialize(latencies.Select(x => new { x.Search, x.Operations })));
        Console.WriteLine("混合负载对账完成 " + JsonSerializer.Serialize(new
        {
            load.Sample,
            load.Watch,
            load.ReplayEvery,
            WalBytes = walBytes,
            FreshnessP95Ms = freshness >= 0 ? freshness : (long?)null,
            RawBytes = inputs.Count == 1 ? inputs[0].Raw.Length : (int?)null,
            Sources = inputs.Select(i => new { i.Name, Bytes = i.Raw.Length, Arrived = i.Groups * 5, i.Expired }),
            TransactionP95Ms = transactions.Length > 0 ? P95(transactions) : (long?)null,
            HeartbeatDelayP95Ms = delays.Length > 0 ? P95(delays) : (long?)null,
            HeartbeatIntervalP95Ms = intervals.Length > 0 ? P95(intervals) : (long?)null,
            load.Rows,
            load.Rate,
            load.Limit,
            load.Seconds,
            load.Outage,
            LagMs = lag,
            Output = throughput,
            AfterBatch = cycles.Select(c => c.Remaining),
            Thirds = thirds,
            Full = cycles.Count(c => c.Batch == load.Limit),
            End = end.Pending,
            Peak = samples.Max(s => s.Pending),
            OldestMs = samples.Max(s => s.AgeMs),
            SearchP95Ms = P95(latencies.Select(pair => pair.Search)),
            OperationsP95Ms = P95(latencies.Select(pair => pair.Operations)),
            StartBytes = before,
            GrowthBytes = after - before,
            RestartMs = restart,
            RecoveryMs = RecoveryMs(load, samples, restart),
            DrainMs = drain,
        }));
    }
}
