using System.Net.Http.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    private static readonly int[] IncidentSizes = [1, 2, 1];
    private static readonly bool[] PreviewModes = [true, false];

    /// <summary>只有观察到数据库实际等待后才断开客户端，持锁期间确认驱动已取消查询，同词可重新执行。</summary>
    [TestMethod]
    public Task AbandonedSearchReleasesDatabaseWait() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        var path = "/api/articles?q=" + Uri.EscapeDataString("市场");
        using var reader = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await using var block = await db.BeginTransactionAsync(ct);
        await using var sql = new NpgsqlCommand("LOCK TABLE processed_article IN ACCESS EXCLUSIVE MODE", db);
        await sql.ExecuteNonQueryAsync(ct);
        // 只观察本例独立 schema 中的关系锁。上限短于驱动的语句超时，防止靠自然超时通过。
        sql.CommandText = """
            SELECT EXISTS(SELECT FROM pg_locks WHERE relation='processed_article'::regclass
                AND database=(SELECT oid FROM pg_database WHERE datname=current_database())
                AND mode='AccessShareLock' AND NOT granted)
            """;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        async Task WaitForReaderAsync(bool waiting)
        {
            while ((bool)(await sql.ExecuteScalarAsync(deadline.Token))! != waiting)
            {
                await Task.Delay(15, deadline.Token);
            }
        }
        var pending = client.GetFromJsonAsync<PageResponse<ArticleView>>(path, reader.Token);
        await WaitForReaderAsync(true);
        await reader.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pending);
        await WaitForReaderAsync(false);
        await block.RollbackAsync(ct);
        var next = await client.GetFromJsonAsync<PageResponse<ArticleView>>(path, ct);
        Assert.AreEqual(0L, next!.Total);
        Assert.IsEmpty(next.Items);
    });

    /// <summary>正文末尾、标题和两个字段同时命中时按文章去重。并发翻页、筛选和后续更新不得沿用旧总数。</summary>
    [TestMethod]
    public Task ConcurrentArticlePagesPreserveLiteralMatchesAndFreshTotals() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('回归','search');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
            VALUES (1,'第一路','s','d'),(1,'第二路','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw)
            SELECT id,id::text,'s','d','' FROM channel ORDER BY channel.id;
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            SELECT CASE WHEN n=3 THEN 2 ELSE 1 END,CASE WHEN n=3 THEN 2 ELSE 1 END,n::text,
                'https://www.stats.gov.cn/'||n,'stats.zxfb.detail','' FROM generate_series(1,4) n ORDER BY n;
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,update_time)
            SELECT id,update_time,'stats.zxfb',2,fetch_url,
                CASE WHEN id IN (1,3) THEN '命中A!%_B' ELSE '标题' END,
                repeat('长文',3000)||CASE WHEN id IN (2,3) THEN '命中a!%_b' ELSE '命中a!xxb' END,'success',now()
            FROM data_detail ORDER BY id;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var path = "/api/articles?q=" + Uri.EscapeDataString("命中A!%_b") + "&pageSize=1";
        async Task<PageResponse<ArticleView>> PageAsync(string extra) =>
            (await client.GetFromJsonAsync<PageResponse<ArticleView>>(path + extra, ct))!;
        var pages = await Task.WhenAll(PageAsync(""), PageAsync("&page=2"), PageAsync("&page=4"),
            PageAsync("&channelId=1&status=success"), PageAsync("&status=failed"), PageAsync(""));
        CollectionAssert.AreEqual(new long[] { 3, 3, 3, 2, 0, 3 }, pages.Select(p => p.Total).ToArray());
        CollectionAssert.AreEqual(new long[] { 3, 2, 2, 3 }, pages.SelectMany(p => p.Items).Select(a => a.Id).ToArray());
        Assert.IsTrue(pages.SelectMany(p => p.Items).All(a => a.Body is null));
        // 直接匹配短汉字与原折叠路径都要覆盖重复命中、越界总数和有大小写的相邻字符。
        foreach (var (word, count) in new[] { ("中", 4), ("命中", 4), ("标题", 2), ("命中a", 4), ("空缺", 0) })
        {
            var url = "/api/articles?pageSize=2&q=" + Uri.EscapeDataString(word);
            var first = await client.GetFromJsonAsync<PageResponse<ArticleView>>(url, ct);
            var beyond = await client.GetFromJsonAsync<PageResponse<ArticleView>>(url + "&page=3", ct);
            Assert.AreEqual((long)count, first!.Total, word);
            Assert.AreEqual(first.Total, beyond!.Total, word);
            Assert.IsEmpty(beyond.Items);
            CollectionAssert.AreEqual(count == 0 ? Array.Empty<long>() : new long[] { 4, word == "标题" ? 2 : 3 },
                first.Items.Select(a => a.Id).ToArray(), word);
        }
        seed.CommandText = "UPDATE processed_article SET body='命中A!%_B' WHERE id=4";
        Assert.AreEqual(1, await seed.ExecuteNonQueryAsync(ct));
        var updated = await PageAsync("");
        Assert.AreEqual(4L, updated.Total);
        Assert.AreEqual(4L, updated.Items.Single().Id);
    });

    /// <summary>汉字恰好占满字段时仍命中。另一字段过短不能阻止匹配，也不能跨标题与正文拼接。</summary>
    [TestMethod]
    public Task ShortSearchChecksTitleAndBodySeparately() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('短词','short');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'短词','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw) VALUES (1,'k','s','d','');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            SELECT 1,1,n::text,'https://www.stats.gov.cn/'||n,'stats.zxfb.detail','' FROM generate_series(1,5) n ORDER BY n;
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,published_at)
            SELECT id,update_time,'stats.zxfb',2,fetch_url,t,b,'success',timestamptz '2026-01-01 00:00+08'
            FROM data_detail JOIN (VALUES (1,'市场','a'),(2,'b','市场'),(3,'市','场'),(4,'市场','市场'),(5,'市场','c')) v(n,t,b)
              ON id=n ORDER BY id;
            UPDATE processed_article SET published_at=NULL WHERE detail_id=5;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        async Task<PageResponse<ArticleView>> ReadAsync(string term, int page) =>
            (await client.GetFromJsonAsync<PageResponse<ArticleView>>(
                $"/api/articles?publishedFrom=2026-01-01&publishedTo=2026-03-31&pageSize=2&page={page}&q={Uri.EscapeDataString(term)}", ct))!;
        var first = await ReadAsync("市场", 1);
        var second = await ReadAsync("市场", 2);
        Assert.AreEqual(3L, first.Total);
        Assert.AreEqual(first.Total, second.Total);
        var hits = first.Items.Concat(second.Items).ToArray();
        CollectionAssert.AreEqual(new long[] { 4, 2, 1 }, hits.Select(a => a.DetailId).ToArray());
        Assert.IsTrue(hits.All(a => a.MatchContext == "市场"));
        Assert.AreEqual(4L, (await ReadAsync("市", 1)).Total);
        Assert.AreEqual(0L, (await ReadAsync("场市", 1)).Total);
    });

    /// <summary>到期按资源所属渠道分组。详情渠道独立记录最近产出，旧版或地址错配均不可计入当前失败。</summary>
    [TestMethod]
    public Task OperationsKeepSourceAndDetailChannelsSeparate() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('回归','preview');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,retention_days)
            VALUES (1,'到期','s','d',1),(1,'无期限','s','d',NULL);
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,create_time)
            VALUES (1,'资源','s','d','',now()-interval '25 hours');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            SELECT 2,1,n::text,'https://www.stats.gov.cn/'||n,'web.html.detail',''
            FROM generate_series(1,5) n ORDER BY n;
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,
                status,fail_count,next_retry_at,last_error)
            SELECT id,update_time,CASE WHEN id=2 THEN 'ths.today' ELSE 'stats.zxfb' END,
                CASE WHEN id=3 THEN 1 ELSE 2 END,CASE WHEN id=4 THEN '旧链接' ELSE fetch_url END,
                'failed',1,now(),'测试' FROM data_detail WHERE id<=4;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var query = services.GetRequiredService<OperationsQuery>();
        foreach (var preview in PreviewModes)
        {
            var view = await query.ReadAsync(ct, preview: preview);
            Assert.AreEqual((4L, 0L, 1L), (view.WaitingArticles, view.UnsupportedDetails, view.FailedArticles));
            var source = view.Channels.Single(c => c.ChannelId == 1);
            var detail = view.Channels.Single(c => c.ChannelId == 2);
            Assert.AreEqual(preview ? (1L, 5L, 4L) : (0L, 0L, 0L),
                (source.ExpiredSources, source.AffectedDetails, source.AffectedArticles));
            Assert.AreEqual((0L, 0L, 0L), (detail.ExpiredSources, detail.AffectedDetails, detail.AffectedArticles));
            Assert.IsNull(source.LastSuccessAt);
            Assert.IsNotNull(detail.LastSuccessAt);
        }
    });

    /// <summary>到期资源可能没有详情，也可能关联多份不同状态的详情。预览与后台巡检只允许到期统计不同。</summary>
    [TestMethod]
    public Task ChannelScanPreservesIndependentCounts() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        // 空库也应有全局汇总，不能把左连接的空行对外显示为渠道。
        var query = services.GetRequiredService<OperationsQuery>();
        var initial = await query.ReadAsync(ct);
        Assert.AreEqual(0, initial.Channels.Count);
        Assert.AreEqual((0L, 0L, 0L), (initial.WaitingArticles, initial.UnsupportedDetails, initial.FailedArticles));
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('回归','scan');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,retention_days)
            VALUES (1,'到期','s','d',2),(1,'空渠道','s','d',NULL);
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,exec_status,create_time,extra)
            VALUES (1,'多详情','s','d','','success',now()-interval '4 days','{"fail_count":"坏值"}'),
                   (1,'无详情','s','d','','pending',now()-interval '3 days','{"wait_host":"example.invalid"}'),
                   (1,'异常','s','d','','failed',now(),'{"next_retry_at":"bad","fail_count":-1}'),
                   (1,'退避','s','d','','failed',now(),jsonb_build_object('next_retry_at',now()+interval '1 hour'));
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,exec_status)
            SELECT 1,1,n::text,'https://www.stats.gov.cn/'||n,
                CASE WHEN n=3 THEN 'unknown' ELSE 'stats.zxfb.detail' END,'',
                CASE WHEN n=4 THEN 'failed' ELSE 'success' END
            FROM generate_series(1,4) n;
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status)
            SELECT id,update_time,'stats.zxfb',CASE WHEN id=2 THEN 1 ELSE 2 END,fetch_url,'标题','内容','success'
            FROM data_detail WHERE id<=2
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var view = await query.ReadAsync(ct);
        var monitor = await query.ReadAsync(ct, preview: false);
        Assert.AreEqual((1L, 1L, 0L), (view.WaitingArticles, view.UnsupportedDetails, view.FailedArticles));
        var channel = view.Channels.Single(c => c.ChannelId == 1);
        Assert.AreEqual((2L, 4L, 2L), (channel.ExpiredSources, channel.AffectedDetails, channel.AffectedArticles));
        Assert.AreEqual((3L, 1L, 1L), (channel.PendingDetails, channel.BlockedDetails, channel.RetryingDetails));
        Assert.AreEqual((1L, 1L), (channel.InvalidRetryDetails, channel.InvalidFailureCountDetails));
        Assert.AreEqual(3L, channel.InvalidRetrySourceId);
        Assert.AreEqual(3L, channel.InvalidFailureCountSourceId);
        Assert.IsNotNull(channel.LastSuccessAt);
        Assert.IsNotNull(channel.OldestPendingAt);
        Assert.AreEqual(channel with { ExpiredSources = 0, AffectedDetails = 0, AffectedArticles = 0 },
            monitor.Channels.Single(c => c.ChannelId == 1));
        var empty = view.Channels.Single(c => c.ChannelId == 2);
        Assert.AreEqual((0L, 0L, 0L), (empty.PendingDetails, empty.BlockedDetails, empty.InvalidRetryDetails));
        Assert.IsNull(empty.LastSuccessAt);
        Assert.IsNull(empty.OldestPendingAt);

        // 同一渠道的未到期详情也要参与全局汇总和最近成功时间，不能扩大到期影响。
        seed.CommandText = """
            WITH source AS (
                INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,exec_status)
                VALUES (1,'新稿','s','d','','success') RETURNING id
            ), detail AS (
                INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
                SELECT 1,id,'新稿','https://www.stats.gov.cn/new','stats.zxfb.detail','' FROM source
                RETURNING id,update_time,fetch_url
            )
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,
                status,fail_count,next_retry_at,last_error)
            SELECT id,update_time,'stats.zxfb',2,fetch_url,'failed',1,now()+interval '1 hour','正文为空' FROM detail
            """;
        await seed.ExecuteNonQueryAsync(ct);
        var mixed = await query.ReadAsync(ct);
        Assert.AreEqual((1L, 1L, 1L), (mixed.WaitingArticles, mixed.UnsupportedDetails, mixed.FailedArticles));
        var updated = mixed.Channels.Single(c => c.ChannelId == 1);
        Assert.AreEqual((2L, 4L, 2L), (updated.ExpiredSources, updated.AffectedDetails, updated.AffectedArticles));
        Assert.IsTrue(updated.LastSuccessAt > channel.LastSuccessAt);
    });

    /// <summary>预览、其他页面和后台巡检争用同一个连接时，各自应能独立完成并维持预览边界。</summary>
    [TestMethod]
    public Task OperationsShareSingleConnectionPool() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('回归','pool');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,retention_days)
            VALUES (1,'共享池','s','d',1);
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,create_time)
            VALUES (1,'到期','s','d','',now()-interval '2 days');
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var query = services.GetRequiredService<OperationsQuery>();
        var options = services.GetRequiredService<IOptions<DatabaseOptions>>().Value;
        await using var pool = new NpgsqlConnection(options.ConnectionString);
        try
        {
            var views = await Task.WhenAll(query.ReadAsync(ct), query.ReadAsync(ct), query.ReadAsync(ct, preview: false));
            Assert.AreEqual(1L, views[0].Channels.Single().ExpiredSources);
            Assert.AreEqual(views[0].Channels.Single(), views[1].Channels.Single());
            Assert.AreEqual(0L, views[2].Channels.Single().ExpiredSources);
            Assert.IsTrue(views.All(v => v.Channels.Single().PendingDetails == 1));
        }
        finally
        {
            // 仅回收这个随机测试 schema 对应的连接池。
            NpgsqlConnection.ClearPool(pool);
        }
    }, services => services.PostConfigure<DatabaseOptions>(options =>
    {
        options.ConnectionString = new NpgsqlConnectionStringBuilder(options.ConnectionString)
        {
            Pooling = true,
            MaxPoolSize = 1,
            Timeout = 5,
        }.ConnectionString;
    }));

    private sealed class AlertLog : ILogger<OperationsMonitor>
    {
        internal List<int> Events { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Events.Add(eventId.Id);
    }

    /// <summary>少量老文章也要提示。阻塞从一条变成两条后回落，真正清零时才允许记录恢复。</summary>
    [TestMethod]
    public Task AgeAndAlertIdentity() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var sql = new NpgsqlCommand("INSERT INTO sys_article_job(kind,status,pending_count) VALUES('incremental','completed',2)", db);
        await sql.ExecuteNonQueryAsync(ct);
        Assert.IsNull((await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.Incremental);
        sql.CommandText = """
            UPDATE sys_article_job SET fresh_pending=1,upgrade_pending=1,retry_pending=0,
                oldest_ready_at=now()-interval '2 days',upgrade_since=now(),last_success_at=now()-interval '1 day'
            """;
        await sql.ExecuteNonQueryAsync(ct);
        var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsTrue(view!.Alerts.Any(x => x.Contains("文章积压", StringComparison.Ordinal)));
        Assert.AreEqual(1L, view.Incremental!.UpgradePending);
        Assert.IsTrue(view.Incremental.LastSuccessAt < view.LastCycleAt);
        var logger = new AlertLog();
        using var monitor = new OperationsMonitor(services.GetRequiredService<OperationsQuery>(),
            services.GetRequiredService<IOptions<MonitoringOptions>>(), logger);
        foreach (var count in IncidentSizes)
        {
            monitor.Publish(new Dictionary<string, string> { ["fault"] = $"增量写入受阻 {count} 条" });
            Assert.AreEqual(1, logger.Events.Count);
        }
        monitor.Publish(new Dictionary<string, string>());
        Assert.AreEqual(2, logger.Events.Count);
        Assert.AreEqual(1401, logger.Events[0]);
        Assert.AreEqual(1402, logger.Events[1]);
    });

    /// <summary>多个渠道与手动执行同时争抢最后一个空位。旧心跳显示空闲也必须遵守库内配额。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(100)]
    public async Task CapacityIsShared(int reported)
    {
        var online = new FakeNodeDirectory();
        var node = HistoryNode(Guid.NewGuid(), "example.invalid") with { RunningTasks = reported };
        online.Add(node);
        await WithConsoleAsync(async (_, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('调度','load');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule)
                SELECT 1,'调度'||n,'stats.zxfb.list','stats.zxfb.detail','{"enabled":true,"interval_seconds":60}'
                FROM generate_series(1,100) n;
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            var loop = services.GetRequiredService<SchedulerLoop>();
            await loop.ScanAsync(ct);
            sql.CommandText = "SELECT count(*) FROM sys_task WHERE status='pushed'";
            Assert.AreEqual(reported == 0 ? 2L : 0L, await sql.ExecuteScalarAsync(ct));
            // 第二次扫描重新读到旧心跳，首批已在途的两个渠道除外，剩余渠道应被库内容量检查拦下。
            await loop.ScanAsync(ct);
            var snapshot = await services.GetRequiredService<OperationsQuery>().ReadAsync(ct);
            Assert.AreEqual(reported == 0 ? 98 : 100, snapshot.AlertItems.Count(a => a.Code == "schedule" && a.Message.Contains("满载", StringComparison.Ordinal)));
            Assert.IsNull((await loop.RunChannelAsync(99, ct)).TaskId);
            sql.CommandText = "SELECT count(*) FROM sys_channel_schedule";
            Assert.AreEqual(reported == 0 ? 2L : 0L, await sql.ExecuteScalarAsync(ct));
            if (reported > 0)
            {
                return;
            }
            sql.CommandText = "UPDATE sys_task SET status='run_failed' WHERE id=1";
            await sql.ExecuteNonQueryAsync(ct);
            var created = await Task.WhenAll(loop.RunChannelAsync(98, ct), loop.RunChannelAsync(99, ct));
            Assert.AreEqual(1, created.Count(x => x.TaskId.HasValue));
            var tasks = services.GetRequiredService<ITaskRepository>();
            var original = (await tasks.GetAsync(1, ct))!;
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, node.NodeId, "blocked", ct));
            Assert.IsFalse(await tasks.TryRedispatchAsync(original, node.NodeId, "manual", ct, manual: true));
            Assert.AreEqual(original.ExtraJson, (await tasks.GetAsync(1, ct))!.ExtraJson);
            sql.CommandText = "UPDATE sys_task SET status='success' WHERE id=2";
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsTrue(await tasks.TryRedispatchAsync(original, node.NodeId, "free", ct));

            // 首选节点心跳仍称空闲，数据库拒绝后必须尝试另一个有空位的兼容节点。
            sql.CommandText = "UPDATE sys_task SET status='run_failed' WHERE id=3";
            await sql.ExecuteNonQueryAsync(ct);
            Assert.IsNotNull((await loop.RunChannelAsync(100, ct)).TaskId);
            var spare = node with { NodeId = Guid.NewGuid(), RunningTasks = 1 };
            online.Add(spare);
            var retry = services.GetRequiredService<TaskRetryService>();
            Assert.AreEqual(RetryOutcome.Dispatched, await retry.RetryAsync(3, ct));
            Assert.AreEqual(spare.NodeId, (await tasks.GetAsync(3, ct))!.NodeId);
        }, services =>
        {
            services.Configure<SchedulerOptions>(o => o.MaxInFlightPerNode = 2);
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(new FakeNodeDispatcher());
        });
    }

    /// <summary>真实调度结果按渠道告警，手动失败、关闭计划和在途互斥均不得伪造等待。</summary>
    [TestMethod]
    public async Task ScheduleWaitTracksReasonUntilAssigned()
    {
        var online = new FakeNodeDirectory();
        var dispatcher = new FakeNodeDispatcher();
        var node = HistoryNode(Guid.NewGuid(), "example.invalid");
        await WithConsoleAsync(async (client, db, services, ct) =>
        {
            await using var sql = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('调度','wait');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule) VALUES
                  (1,'到期','stats.zxfb.list','stats.zxfb.detail','{"enabled":true,"interval_seconds":60}'),
                  (1,'未启用','stats.zxfb.list','stats.zxfb.detail','{}')
                """, db);
            await sql.ExecuteNonQueryAsync(ct);
            var loop = services.GetRequiredService<SchedulerLoop>();
            var logger = new AlertLog();
            using var monitor = new OperationsMonitor(services.GetRequiredService<OperationsQuery>(),
                services.GetRequiredService<IOptions<MonitoringOptions>>(), logger);
            async Task CheckAsync(string? reason)
            {
                var view = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
                Assert.IsNotNull(view);
                CollectionAssert.AreEqual(view.Alerts.ToArray(), view.AlertItems.Select(a => a.Message).ToArray());
                var waits = view.AlertItems.Where(a => a.Code == "schedule").ToArray();
                monitor.Publish(waits.ToDictionary(a => a.Key, a => a.Message));
                if (reason is null)
                {
                    Assert.IsEmpty(waits);
                    return;
                }
                Assert.HasCount(1, waits);
                Assert.AreEqual("schedule:1", waits[0].Key);
                Assert.AreEqual(1L, waits[0].ChannelId);
                Assert.AreEqual("warning", waits[0].Severity);
                StringAssert.Contains(waits[0].Message, reason);
            }

            Assert.IsNull((await loop.RunChannelAsync(2, ct)).TaskId);
            await CheckAsync(null);
            await loop.ScanAsync(ct);
            await CheckAsync("无在线");
            await loop.ScanAsync(ct);
            await CheckAsync("无在线");
            Assert.HasCount(1, logger.Events);
            online.Add(node with { AllowedHosts = new HashSet<string> { "example.invalid" } });
            await loop.ScanAsync(ct);
            await CheckAsync("能力不符");
            online.Add(node with { RunningTasks = 100 });
            await loop.ScanAsync(ct);
            await CheckAsync("满载");
            sql.CommandText = "SELECT count(*) FROM sys_channel_schedule";
            Assert.AreEqual(0L, await sql.ExecuteScalarAsync(ct));
            Assert.IsEmpty(dispatcher.Dispatches);
            online.Add(node);
            await loop.ScanAsync(ct);
            await loop.ScanAsync(ct);
            await CheckAsync(null);
            Assert.HasCount(1, dispatcher.Dispatches);
            Assert.AreEqual(1L, await sql.ExecuteScalarAsync(ct));
            CollectionAssert.AreEqual(new List<int> { 1401, 1401, 1401, 1402 }, logger.Events);
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(online);
            services.AddSingleton<INodeDispatcher>(dispatcher);
        });
    }
}
