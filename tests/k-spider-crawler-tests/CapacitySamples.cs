using System.Diagnostics;
using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    // 每个来源独立领取，历史队列不能误拿同名的追新链接。
    private sealed record StreamInput(string Name, Listing Item, byte[] Raw, ChannelRound Fresh, ChannelRound History,
        int Groups, int Expired);

    /// <summary>预先写入每个来源的登记原稿，供加工进程生成存量复制用的母本。</summary>
    private async Task<List<StreamInput>> PrepareStreamsAsync(RoundRepository store, Load load)
    {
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
        return inputs;
    }

    /// <summary>确认所有母本已加工后再复制存量、准备可选索引和每个来源独立的回填队列。</summary>
    private async Task PrepareHistoryAsync(RoundRepository store, List<StreamInput> inputs, Load load)
    {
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
}
