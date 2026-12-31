using System.Net.Http.Json;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository;
using KSpider.Admin.Repository.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>巡检与页面读取同一组数据。预览开关也用于快照与加工队列对照，告警日志按例创建。</summary>
public sealed partial class ConsoleLiveTests
{
    private static readonly int[] IncidentSizes = [1, 2, 1];
    private static readonly bool[] PreviewModes = [true, false];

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
}
