using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>从登记原文重放开始，对照日期选择率、相同与不同查询及最后一个读者取消后的恢复。</summary>
    [TestMethod]
    public Task ArticleSearchWindowsAndCancellation() => RunSearchAsync(SearchTrial.Windows);

    /// <summary>在同一份存量上交替测试两类宽范围，先读后混跑。大库档仅从容量脚本启动。</summary>
    [TestMethod]
    public Task ArticleSearchUnderWritePressure() => RunSearchAsync(SearchTrial.Pressure);

    /// <summary>仅在测试客户端限制并发，共用写入、取消、语料核对和隔离库防护。</summary>
    [TestMethod]
    public Task ArticleSearchAdmissionAndDeadlines() => RunSearchAsync(SearchTrial.Admission);

    /// <summary>多客户端只在测试端共享名额，真实管理端与加工进程不加载任何实验配置。</summary>
    [TestMethod]
    public Task ArticleSearchAcrossClients() => RunSearchAsync(SearchTrial.Clients);

    private enum SearchTrial { Windows, Pressure, Admission, Clients }

    // 每个客户端使用独立连接池，所有实验都只访问本机回环地址并禁用代理和重定向。
    private static HttpClient SearchClient(int port) => new(new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false,
    })
    {
        BaseAddress = new Uri($"http://127.0.0.1:{port}/api/"),
        Timeout = TimeSpan.FromSeconds(15),
    };

    private async Task RunSearchAsync(SearchTrial trial)
    {
        // 普通 Live 只跑小样本。扩容必须由私有实例和启动脚本同时自证，不能仅依赖环境中的篇数。
        var rows = 600;
        if (Environment.GetEnvironmentVariable("K_SPIDER_SEARCH_SOCKET") is { } socket)
        {
            var load = Load.Read(_connectionString);
            Assert.AreEqual(new NpgsqlConnectionStringBuilder(_connectionString).Host, socket);
            Assert.AreEqual(socket, await ScalarAsync<string>("SELECT current_setting('k_spider.search_socket')"));
            Assert.IsTrue(load is { Sample: "corpus", Rows: 600 or 30000 or 300000, TrialSocket: null });
            rows = load.Rows;
        }
        var connection = new NpgsqlConnectionStringBuilder(_connectionString)
        {
            Pooling = true,
            ApplicationName = _schema,
        }.ConnectionString;
        await PrepareSearchCorpusAsync(rows, connection);
        var (rest, grpc) = LoopbackPorts();
        await using var admin = new TestService("admin", connection, $"--Admin:Endpoints:RestPort={rest}",
            $"--Admin:Endpoints:GrpcPort={grpc}", "--Admin:Monitoring:IntervalSeconds=2");
        using var http = SearchClient(rest);
        await UntilAsync("检索试验管理端就绪", "SELECT EXISTS(SELECT FROM sys_monitor_sample)");
        await CheckSearchAsync(http, "", 0, rows, _ct);
        // 合盖时单调时钟可能暂停。整段复核也覆盖单读、等锁取消、排空及恢复，不只检查突发本身。
        var wall = DateTimeOffset.UtcNow;
        var measurement = Stopwatch.StartNew();
        await CancelSearchAsync(http, rows);
        if (trial == SearchTrial.Clients)
        {
            using var second = SearchClient(rest);
            using var third = SearchClient(rest);
            await WithSearchWriterAsync(http, rows, connection, () => MeasureClientsAsync([http, second, third], rows));
        }
        else if (trial == SearchTrial.Admission)
        {
            await WithSearchWriterAsync(http, rows, connection, () => MeasureAdmissionAsync(http, rows));
        }
        else if (trial == SearchTrial.Pressure)
        {
            await MeasurePressureAsync(http, rows, connection);
        }
        else
        {
            await MeasureWindowsAsync(http, rows);
        }
        var offset = Math.Abs((DateTimeOffset.UtcNow - wall - measurement.Elapsed).TotalMilliseconds);
        Assert.IsLessThan(1000d, offset, "整段检索时钟偏移");
        if (trial == SearchTrial.Clients)
        {
            Console.WriteLine($"多端检索对账完成 存量={rows} 时钟偏移毫秒={offset:F1}");
        }
        else if (trial == SearchTrial.Admission)
        {
            Console.WriteLine($"检索排队对账完成 存量={rows} 时钟偏移毫秒={offset:F1}");
        }
        else if (trial == SearchTrial.Pressure)
        {
            Console.WriteLine($"并发读写对账完成 存量={rows} 时钟偏移毫秒={offset:F1}");
        }
        else
        {
            Console.WriteLine($"检索窗口对账完成 存量={rows} 缺时间={rows / 10} 时钟偏移毫秒={offset:F1}");
        }
    }

    private async Task MeasureWindowsAsync(HttpClient http, int rows)
    {
        // 六篇在每个日期桶中各占相同比例。字面命中数独立取自六篇母本，拒绝夹具或解析漂移造成的空对照。
        const string absent = "未收录长检索词";
        foreach (var word in new[] { "", "市场", "2026", absent })
        {
            await using var sql = new NpgsqlCommand("""
                SELECT count(*) FROM processed_article WHERE detail_id<=6
                    AND (strpos(title,@word)>0 OR strpos(body,@word)>0)
                """, _db);
            sql.Parameters.AddWithValue("word", word);
            var hits = (long)(await sql.ExecuteScalarAsync(_ct))!;
            Assert.AreEqual(word switch { "" => 6L, "市场" => 5L, "2026" => 4L, _ => 0L }, hits, word);
            foreach (var days in new[] { 1, 10, 90, 0 })
            {
                var expected = rows / 600 * hits * (days == 0 ? 100 : days);
                // 各档先独立读一次，即使突发全部超时也必须先证明该筛选能得到正确结果。
                var single = await CheckSearchAsync(http, word, days, expected, _ct);
                Console.WriteLine($"单读 词={word} 天={days} 命中={expected} 毫秒={single}");
                if (word.Length != 0)
                {
                    await SearchBurstAsync(http, word, days, expected, rows == 600 ? 3 : 12, false);
                }
                if (word == absent)
                {
                    await SearchBurstAsync(http, word, days, 0, rows == 600 ? 3 : 12, true);
                    if (rows > 600)
                    {
                        await SearchBurstAsync(http, word, days, 0, 60, false);
                        await SearchBurstAsync(http, word, days, 0, 60, true);
                    }
                }
            }
        }
    }

    /// <summary>先测真实六篇旧结果的可恢复比例，再单独造有明确分母的日期分布，不能拿后者推断线上缺失率。</summary>
    private async Task PrepareSearchCorpusAsync(int rows, string connection)
    {
        var names = new Load(rows, 5, 100, 4, 0, "corpus").Sources;
        var store = new RoundRepository(connection);
        for (var i = 0; i < names.Length; i++)
        {
            var (item, raw) = await PrepareSampleAsync(names[i], i);
            var round = await StartLoadRoundAsync(store, i * 2 + 1);
            await store.SaveListAsync(round, "web", [item], _ct);
            await SaveSampleAsync(store, round, item.Address, raw);
            Assert.AreEqual(1, await store.FinishAsync(round.Dispatch, null, _ct));
        }
        await using (var worker = new TestService("process", connection, "--watch", "1"))
        {
            await UntilAsync("母本时间", "SELECT count(*)=6 FROM processed_article WHERE status='success' AND published_at IS NOT NULL");
            await ExecuteAsync("UPDATE processed_article SET published_at=NULL");
            foreach (var end in new[] { 0, 3, 6 })
            {
                if (end != 0)
                {
                    await ExecuteAsync($"INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',{end - 2},{end})");
                    await UntilAsync("分段补齐旧文", $"SELECT EXISTS(SELECT FROM sys_article_job WHERE kind='replay' AND status='completed' AND to_id={end} AND succeeded=3)");
                }
                var missing = await ScalarAsync<long>("SELECT count(*) FROM processed_article WHERE published_at IS NULL");
                Assert.AreEqual(6L - end, missing);
                Assert.IsTrue(await ScalarAsync<bool>($"SELECT bool_and((published_at IS NULL)=(detail_id>{end})) FROM processed_article"));
                Console.WriteLine($"旧文 总数=6 已重放={end} 缺时间={missing}");
            }
        }
        await ExecuteAsync("UPDATE processed_article SET published_at=timestamptz '2026-01-01 00:00+08'");
        await SeedArticlesAsync(rows, names.Length, spreadDates: true);
        await ExecuteAsync("ANALYZE data_source; ANALYZE data_detail; ANALYZE processed_article");
        Assert.IsTrue(await ScalarAsync<bool>($"""
            SELECT count(*)={rows} AND count(*) FILTER (WHERE published_at IS NULL)={rows / 10}
            FROM processed_article
            """));
    }

    private static async Task<long> CheckSearchAsync(HttpClient http, string word, int days, long expected, CancellationToken ct,
        int offset = 0)
    {
        // 平移起点以产生不同条件，不引入分页、额外筛选或同条件合并。
        var first = new DateOnly(2026, 1, 1).AddDays(offset);
        var end = first.AddDays(days - 1);
        var range = days == 0 ? "" : FormattableString.Invariant($"&publishedFrom={first:yyyy-MM-dd}&publishedTo={end:yyyy-MM-dd}");
        var start = Stopwatch.GetTimestamp();
        using var doc = JsonDocument.Parse(await http.GetStringAsync("articles?q=" + Uri.EscapeDataString(word) + range, ct));
        var elapsed = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Assert.AreEqual(expected, doc.RootElement.GetProperty("total").GetInt64());
        var items = doc.RootElement.GetProperty("items");
        Assert.AreEqual(Math.Min(20L, expected), (long)items.GetArrayLength());
        foreach (var item in items.EnumerateArray())
        {
            if (days > 0)
            {
                var local = item.GetProperty("publishedAt").GetDateTimeOffset().ToOffset(TimeSpan.FromHours(8));
                Assert.IsTrue(DateOnly.FromDateTime(local.Date) >= first && DateOnly.FromDateTime(local.Date) <= end);
            }
            if (word.Length > 0)
            {
                var context = item.GetProperty("matchContext").GetString();
                Assert.IsNotNull(context);
                Assert.Contains(word, context);
            }
        }
        return elapsed;
    }

    // 仅观察本例管理端的列表语句，忽略同库巡检和其他并发测试。每次都在新事务中取活动快照。
    private async Task<long> WaitForSearchAsync(bool blocked)
    {
        var watch = Stopwatch.StartNew();
        var condition = blocked ? "AND wait_event_type='Lock'" : "";
        while (watch.Elapsed < TimeSpan.FromSeconds(10))
        {
            var active = await ScalarAsync<bool>($"""
                SELECT EXISTS(SELECT FROM pg_stat_activity WHERE application_name='{_schema}' AND state='active'
                    AND position('WITH matches AS' in query)>0 {condition})
                """);
            if (active == blocked)
            {
                return watch.ElapsedMilliseconds;
            }
            await Task.Delay(10, _ct);
        }
        throw new TimeoutException(blocked ? "检索未在锁上等待" : "请求结束后检索仍在运行");
    }

    /// <summary>持锁期间确认取消已到达数据库，排除解锁后语句自然结束造成的假通过。</summary>
    private async Task CancelSearchAsync(HttpClient http, int rows)
    {
        await using var blocker = new NpgsqlConnection(_connectionString);
        await blocker.OpenAsync(_ct);
        await using var transaction = await blocker.BeginTransactionAsync(_ct);
        await using var sql = new NpgsqlCommand("LOCK TABLE processed_article IN ACCESS EXCLUSIVE MODE", blocker, transaction);
        await sql.ExecuteNonQueryAsync(_ct);
        using var stop = new CancellationTokenSource();
        var pending = CheckSearchAsync(http, "市场", 1, rows / 120, stop.Token);
        await WaitForSearchAsync(true);
        var watch = Stopwatch.StartNew();
        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        await WaitForSearchAsync(false);
        var cancelMs = watch.ElapsedMilliseconds;
        await transaction.RollbackAsync(_ct);
        var retry = await CheckSearchAsync(http, "市场", 1, rows / 120, _ct);
        Console.WriteLine($"持锁取消 数据库停止毫秒={cancelMs} 同条件重试毫秒={retry}");
    }

    // 排除并行工作进程，只计本例管理端的列表语句。采样峰值不能代表瞬时连接上限。
    private async Task<int> SampleSearchPeakAsync(Task requests)
    {
        var peak = 0;
        while (!requests.IsCompleted)
        {
            peak = Math.Max(peak, await ScalarAsync<int>($"""
                SELECT count(*)::int FROM pg_stat_activity WHERE application_name='{_schema}' AND state='active'
                    AND backend_type='client backend' AND position('WITH matches AS' in query)>0
                """));
            await Task.WhenAny(requests, Task.Delay(100, _ct));
        }
        return peak;
    }

    private async Task SearchBurstAsync(HttpClient http, string word, int days, long expected, int count, bool distinct,
        bool sample = false)
    {
        // 只把客户端自己的期限计为超时。服务器错误、内容不符或其他取消都要让本轮失败。
        async Task<long?> RequestAsync(int i)
        {
            var term = distinct ? word + i.ToString(CultureInfo.InvariantCulture) : word;
            try
            {
                return await CheckSearchAsync(http, term, days, expected, _ct);
            }
            catch (OperationCanceledException ex) when (ex.InnerException is TimeoutException && count >= 12)
            {
                return null;
            }
        }
        var started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        var requests = Task.WhenAll(Enumerable.Range(0, count).Select(RequestAsync));
        var peak = 0;
        long?[] times;
        try
        {
            if (sample)
            {
                peak = await SampleSearchPeakAsync(requests);
            }
        }
        finally
        {
            times = await requests;
        }
        Assert.IsLessThan(1000d, Math.Abs((DateTimeOffset.UtcNow - started - watch.Elapsed).TotalMilliseconds), "时钟偏移");
        var drain = await WaitForSearchAsync(false);
        var ok = times.OfType<long>().Order().ToArray();
        // 超时样本保留在分母中，未观测到的分位给出客户端期限下界。
        string Percentile(double fraction)
        {
            var index = (int)Math.Ceiling(count * fraction) - 1;
            return index < ok.Length ? ok[index].ToString(CultureInfo.InvariantCulture) : ">=15000";
        }
        // 客户端已返回不等于服务已恢复，超时后还需以相同范围重查并校验。
        var retry = ok.Length == count ? (long?)null : await CheckSearchAsync(http, distinct ? word + "0" : word, days, expected, _ct);
        var details = sample ? $" P50毫秒={Percentile(0.5)} 活动峰值={peak}" : "";
        Console.WriteLine($"突发 词={word} 天={days} 异词={distinct} 并发={count} 超时={count - ok.Length} P95毫秒={Percentile(0.95)} 排空毫秒={drain} 重试毫秒={retry}{details}");
    }
}
