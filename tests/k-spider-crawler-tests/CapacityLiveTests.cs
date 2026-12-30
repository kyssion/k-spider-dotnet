using System.Globalization;
using KSpider.Crawler.Channel;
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

    /// <summary>所有进程和连接都在这一轮内释放。预热、存量构建和最终核对均在投递计时窗之外。</summary>
    private async Task MeasureAsync(Load load)
    {
        // 联调夹具默认每次新建物理连接。恢复服务通常使用的池化，仍隔离到本用例的 search_path。
        var connection = new NpgsqlConnectionStringBuilder(_connectionString) { Pooling = true }.ConnectionString;
        var store = new RoundRepository(connection);
        var inputs = await PrepareStreamsAsync(store, load);
        await using var worker = new TestService("process", connection, "--watch", load.Watch.ToString(CultureInfo.InvariantCulture), "--limit",
            load.Limit.ToString(CultureInfo.InvariantCulture));
        await PrepareHistoryAsync(store, inputs, load);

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
        var window = await RunWindowAsync(load, store, inputs, worker, http);
        var walBytes = await WalAsync() - wal;
        var after = await StorageAsync();

        var expected = load.Rows + load.Duration * load.Rate;
        if (load.Sample == "corpus")
        {
            await CheckKeywordsAsync(http, inputs, window.Readings);
            await CheckProvenanceAsync(http, inputs);
        }
        // 只用新增详情及对应加工结果的实际提交时间。共享库未开启提交时间时不作估算。
        var tracking = await ScalarAsync<bool>("SELECT current_setting('track_commit_timestamp')='on'");
        var freshness = tracking ? await ScalarAsync<long>($"""
            SELECT percentile_disc(0.95) WITHIN GROUP (ORDER BY
                (extract(epoch FROM pg_xact_commit_timestamp(a.xmin)-pg_xact_commit_timestamp(d.xmin))*1000)::bigint)
            FROM data_detail d JOIN processed_article a ON a.detail_id=d.id WHERE d.id>{load.Rows}
            """) : -1;
        await CheckLoadAsync(load, inputs, expected, window.Replays);
        PrintLoad(load, inputs, window.Samples, window.Readings, before, after, window.Restart, window.Drain,
            window.Lag, initialCycle, walBytes, freshness);
    }
}
