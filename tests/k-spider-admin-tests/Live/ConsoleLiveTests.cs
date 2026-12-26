using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Hosting;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Grpc.Execution;
using KSpider.Admin.WebHosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

/// <summary>在临时 schema 上通过真实 HTTP 请求验收控制台，不读取开发库业务表。</summary>
[TestClass]
[TestCategory("Live")]
public sealed partial class ConsoleLiveTests
{
    private static readonly string[] InvalidJobFilters = ["id=0", "page=-1", "pageSize=101", "kind=other", "status=active"];
    private static readonly string[] TaskStatuses = ["pushing", "pushed", "running", "success", "cancelled", "push_failed", "run_failed", "abandoned"];

    /// <summary>同一意图并发与回执丢失后的重试均不得创建第二条或重置已提交进度。</summary>
    [TestMethod]
    public Task ReplayRetriesKeepOneJobWithoutResettingProgress() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        var request = new ReplayRequest(2, 9, Guid.NewGuid());
        async Task<long> SubmitAsync(ReplayRequest body)
        {
            using var response = await client.PostAsJsonAsync("/api/article-jobs", body, ct);
            Assert.AreEqual(HttpStatusCode.Accepted, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<Dictionary<string, long>>(ct);
            return result!["id"];
        }

        var ids = await Task.WhenAll(SubmitAsync(request), SubmitAsync(request));
        Assert.AreEqual(ids[0], ids[1]);
        await using var progress = new NpgsqlCommand("UPDATE sys_article_job SET last_id=5,status='paused'", db);
        Assert.AreEqual(1, await progress.ExecuteNonQueryAsync(ct));
        Assert.AreEqual(ids[0], await SubmitAsync(request));
        using var conflict = await client.PostAsJsonAsync("/api/article-jobs", request with { ToId = 10 }, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, conflict.StatusCode);
        using var empty = await client.PostAsJsonAsync("/api/article-jobs", request with { RequestId = Guid.Empty }, ct);
        Assert.AreEqual(HttpStatusCode.BadRequest, empty.StatusCode);
        var saved = (await client.GetFromJsonAsync<ArticleJobView[]>("/api/article-jobs", ct))!.Single();
        Assert.AreEqual(5L, saved.LastId);
        Assert.AreEqual("paused", saved.Status);
        Assert.AreNotEqual(ids[0], await SubmitAsync(request with { RequestId = Guid.NewGuid() }));
        var legacy = request with { RequestId = null };
        Assert.AreNotEqual(await SubmitAsync(legacy), await SubmitAsync(legacy));
    });

    /// <summary>用不等量的状态分布区分聚合错误，包含同一时刻的失败和更晚的成功。</summary>
    [TestMethod]
    public Task OverviewCountsAndLatestFailuresAreReadOnly() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        var empty = await client.GetFromJsonAsync<OverviewResponse>("/api/overview", ct);
        Assert.IsNotNull(empty);
        Assert.AreEqual(8, empty.Tasks.ByStatus.Count);
        Assert.IsTrue(empty.Tasks.ByStatus.Values.All(count => count == 0));
        Assert.IsEmpty(empty.RecentFailures);
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('总览','总览');
            INSERT INTO channel(category_id, channel_name, source_adapter, detail_adapter, status)
            SELECT 1, '渠道' || n, 'list','detail', s FROM
                unnest(ARRAY['active','paused','paused','retired']) WITH ORDINALITY AS channels(s,n);
            INSERT INTO sys_node(node_id,node_type,status)
            SELECT gen_random_uuid(), 'crawler', s FROM unnest(ARRAY['online','offline','offline']) AS nodes(s);
            INSERT INTO sys_task(node_id,task_type,task_detail,status,update_time)
            SELECT gen_random_uuid(),'channel_round','{"channel_id":1}',s,
                now() - (20 - n / 2) * interval '1 minute'
            FROM unnest(ARRAY['pushing','pushed','running','cancelled','push_failed','run_failed',
                'abandoned','push_failed','run_failed','abandoned','push_failed','run_failed',
                'abandoned','push_failed','run_failed','abandoned','success']) WITH ORDINALITY AS jobs(s,n)
            ORDER BY n;
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var result = await client.GetFromJsonAsync<OverviewResponse>("/api/overview", ct);
        Assert.IsNotNull(result);
        Assert.AreEqual(new ChannelOverview(4, 1, 2, 1), result.Channels);
        Assert.AreEqual(new NodeOverview(3, 1, 2), result.Nodes);
        Assert.AreEqual(17L, result.Tasks.Total);
        Assert.AreEqual(8, result.Tasks.ByStatus.Count);
        foreach (var status in TaskStatuses)
        {
            Assert.AreEqual(status is "push_failed" or "run_failed" or "abandoned" ? 4L : 1L, result.Tasks.ByStatus[status], status);
        }
        CollectionAssert.AreEqual(Enumerable.Range(7, 10).Reverse().Select(id => (long)id).ToArray(),
            result.RecentFailures.Select(failure => failure.TaskId).ToArray());
        Assert.IsTrue(result.RecentFailures.All(f => f.Status is "push_failed" or "run_failed" or "abandoned"));
        // 同时检查注册端点，防止写端点误返回 404 造成假阳性。
        var overview = services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Single(endpoint => endpoint.RoutePattern.RawText == "/api/overview");
        Assert.AreEqual("GET", overview.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods.Single());
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Delete, HttpMethod.Patch })
        {
            using var request = new HttpRequestMessage(method, "/api/overview");
            using var response = await client.SendAsync(request, ct);
            // SPA 的 API 兜底对没有匹配端点的请求固定返回 404。
            Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode);
        }
    });

    /// <summary>不可解析的旧任务不能阻断其他渠道恢复，也不能导致排障页面整体失败。</summary>
    [TestMethod]
    public Task MalformedHistoryIsIsolatedFromHealthyChannels() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra,create_time) VALUES
              (gen_random_uuid(),'channel_round','{"channel_id":7}','success','{}','2026-01-01 08:00+08'),
              (gen_random_uuid(),'channel_round','{"channel_id":"7"}','run_failed','{"fail_count":2}','2026-01-02 08:00+08'),
              (gen_random_uuid(),'channel_round','{"channel_id":null}','abandoned','{"fail_count":"bad"}',now()),
              (gen_random_uuid(),'channel_round','{"channel_id":"999999999999999999999"}','push_failed','{}',now());
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var last = await services.GetRequiredService<ITaskRepository>().GetLastRunTimesAsync(ct);
        Assert.AreEqual(1, last.Count);
        Assert.AreEqual(new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc), last[7]);
        var result = await client.GetFromJsonAsync<OverviewResponse>("/api/overview", ct);
        Assert.IsNotNull(result);
        Assert.AreEqual(4L, result.Tasks.Total);
        Assert.AreEqual(3, result.RecentFailures.Count);
        Assert.AreEqual(2, result.RecentFailures.Single(row => row.ChannelId == 7).FailCount);
        Assert.AreEqual(2, result.RecentFailures.Count(row => row.ChannelId == 0 && row.FailCount == 0));
    });

    /// <summary>从真实 HTTP 验证文章、查询、影响预览、失败原因及缺失唯一键时的启动保护。</summary>
    [TestMethod]
    public Task OperationsPreviewNeverRemovesSourceAndQueuesExplicitRanges() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        var store = services.GetRequiredService<PostgresOperationsRepository>();
        await store.CheckSchemaAsync(ct);
        await using var setup = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,retention_days,schedule,update_time)
            VALUES (1,'测试渠道','s','d',1,'{"enabled":true,"interval_seconds":3600}',now()-interval '7 days'),(1,'永久','s','d',NULL,'{}',now());
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,create_time,update_time)
            SELECT id,'a','s','abc','d',now()-interval '3 days',now()-interval '3 days' FROM channel ORDER BY id;
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw)
            SELECT 1,1,n::text,'https://www.stats.gov.cn/','stats.zxfb.detail','raw' FROM generate_series(1,2) n;
            UPDATE data_detail SET create_time=now()-interval '3 days', update_time=now()-interval '3 days';
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status)
            VALUES (1,now()-interval '3 days','stats.zxfb',2,'https://www.stats.gov.cn/','标题','测试%正文','success');
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,status,fail_count,next_retry_at,last_error)
            VALUES (2,now()-interval '3 days','stats.zxfb',2,'https://www.stats.gov.cn/','failed',1,now(),'没有正文');
            INSERT INTO sys_task(node_id,task_type,task_detail,status)
            SELECT gen_random_uuid(),'channel_round','{"channel_id":1}','abandoned' FROM generate_series(1,3);
            INSERT INTO sys_article_job(kind,status,pending_count) VALUES ('incremental','completed',120);
            """, db);
        await setup.ExecuteNonQueryAsync(ct);
        var items = await client.GetFromJsonAsync<PageResponse<ArticleView>>("/api/articles?channelId=1&q=%25", ct);
        Assert.AreEqual(1L, items!.Total);
        Assert.IsNull(items.Items.Single().Body);
        var article = await client.GetFromJsonAsync<ArticleView>("/api/articles/1", ct);
        Assert.AreEqual("测试%正文", article!.Body);
        var beyond = await client.GetFromJsonAsync<PageResponse<ArticleView>>("/api/articles?channelId=1&q=%25&page=2", ct);
        Assert.AreEqual(1L, beyond!.Total);
        Assert.IsEmpty(beyond.Items);
        // 通配符和转义符本身只能字面命中。标题与正文均保留大小写不敏感的检索。
        var literal = await client.GetFromJsonAsync<PageResponse<ArticleView>>("/api/articles?q=_", ct);
        Assert.AreEqual(0L, literal!.Total);
        await using var update = new NpgsqlCommand("UPDATE processed_article SET title='a!_%B' WHERE detail_id=1", db);
        await update.ExecuteNonQueryAsync(ct);
        var escaped = await client.GetFromJsonAsync<PageResponse<ArticleView>>("/api/articles?q=A!_%25b", ct);
        Assert.AreEqual(1L, escaped!.Total);
        Assert.AreEqual(1L, escaped.Items.Single().Id);
        var failed = await client.GetFromJsonAsync<PageResponse<ArticleView>>("/api/articles?status=failed", ct);
        Assert.AreEqual("没有正文", failed!.Items.Single().LastError);
        using var invalid = await client.GetAsync("/api/articles?pageSize=101", ct);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var reversed = await client.PostAsJsonAsync("/api/article-jobs", new ReplayRequest(3, 2), ct);
        Assert.AreEqual(HttpStatusCode.BadRequest, reversed.StatusCode);
        using var enqueue = await client.PostAsJsonAsync("/api/article-jobs", new ReplayRequest(1, 2), ct);
        Assert.AreEqual(HttpStatusCode.Accepted, enqueue.StatusCode);
        var jobs = await client.GetFromJsonAsync<ArticleJobView[]>("/api/article-jobs", ct);
        Assert.AreEqual(2L, jobs!.Single(j => j.Status == "queued").ToId);
        var data = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.AreEqual(120L, data!.Pending);
        Assert.AreEqual(1L, data.FailedArticles);
        Assert.AreEqual(1L, data.QueuedJobs);
        Assert.AreEqual(7, data.Alerts.Count);
        Assert.Contains("渠道 1 详情积压已达 24 小时", data.Alerts);
        Assert.Contains("渠道 2 详情积压已达 24 小时", data.Alerts);
        Assert.AreEqual(5, data.Alerts.Count(a => !a.Contains("详情积压", StringComparison.Ordinal)));
        var channel = data.Channels.Single(c => c.ChannelId == 1);
        Assert.IsTrue(channel.Stale);
        Assert.IsTrue(channel.RepeatedFailure);
        Assert.AreEqual(1L, channel.ExpiredSources);
        Assert.AreEqual(2L, channel.AffectedDetails);
        Assert.AreEqual(2L, channel.AffectedArticles);
        Assert.AreEqual(0L, data.Channels.Single(c => c.ChannelId == 2).ExpiredSources);
        await using var count = new NpgsqlCommand("""
            SELECT (SELECT count(*) FROM data_source)+(SELECT count(*) FROM data_detail)+(SELECT count(*) FROM processed_article)
            """, db);
        Assert.AreEqual(6L, await count.ExecuteScalarAsync(ct));
        await using var change = new NpgsqlCommand("ALTER TABLE data_source DROP CONSTRAINT data_source_uk", db);
        await change.ExecuteNonQueryAsync(ct);
        await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => store.CheckSchemaAsync(ct));
    });

    /// <summary>回填历史可重复执行，清理后进度仍在，版本冲突不推进。</summary>
    [TestMethod]
    public Task ScheduleProgressSurvivesHistoryCleanup() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var store = services.GetRequiredService<ITaskRepository>();
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('调度','调度');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'频道','a','b');
            INSERT INTO sys_task(node_id,task_type,task_detail,status,create_time)
            VALUES(gen_random_uuid(),'channel_round','{"channel_id":1}','success','2026-01-01 09:00+00')
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var baseline = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "002_sys_tables.sql"), ct);
        await using var upgrade = new NpgsqlCommand(baseline, db);
        await upgrade.ExecuteNonQueryAsync(ct);
        var cutoff = (await store.GetDatabaseUtcNowAsync(ct)).AddDays(1);
        Assert.AreEqual(1, await store.DeleteTerminalOlderThanAsync(cutoff, 10, ct));
        Assert.AreEqual(new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc), (await store.GetLastRunTimesAsync(ct))[1]);
        // 月初只触发一次，历史在第八天清空也不能让重启后的第十二天重复补跑。
        var cache = new ChannelRuntimeCache();
        cache.Reset(await store.GetLastRunTimesAsync(ct));
        var monthly = ChannelSchedule.Parse("""{"enabled":true,"cron":"0 9 1 * *","timezone":"UTC"}""");
        var evaluator = new ChannelScheduleEvaluator();
        var start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        Assert.IsFalse(evaluator.IsDue(monthly, start.AddDays(11), cache.GetLastRun(1), start.AddDays(-1)));
        Assert.IsTrue(evaluator.IsDue(monthly, start.AddMonths(1), cache.GetLastRun(1), start.AddDays(-1)));
        var input = new SysTaskInsert(Guid.NewGuid(), "channel_round", """{"channel_id":1}""", "success", "{}", 1);
        var task = await store.InsertAsync(input, ct);
        await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.ChannelUnavailableException>(() =>
            store.InsertAsync(input with { RequiredChannelUpdateTime = cutoff }, ct));
        Assert.AreEqual(1, await store.DeleteTerminalOlderThanAsync(cutoff, 10, ct));
        await upgrade.ExecuteNonQueryAsync(ct);
        Assert.AreEqual(task.CreateTime, (await store.GetLastRunTimesAsync(ct))[1]);
    });

    /// <summary>跨页期间即使前一行已转终态，也不能跳过同时间戳的剩余任务。</summary>
    [TestMethod]
    public Task StaleReaderContinuesAcrossEqualTimestamps() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,update_time)
            SELECT gen_random_uuid(),'channel_round','{}','run_failed',
                   '2026-01-01 08:00:00.123456+08'::timestamptz + (n / 4) * interval '1 microsecond'
            FROM generate_series(1, 5) AS n
            """, db);
        await seed.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<ITaskRepository>();
        var cutoff = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var first = await store.FindStaleAsync(cutoff, 2, ct);
        Assert.AreEqual(2L, first[^1].Id);
        await using var complete = new NpgsqlCommand("UPDATE sys_task SET status='success' WHERE id=1", db);
        await complete.ExecuteNonQueryAsync(ct);
        var next = await store.FindStaleAsync(cutoff, 3, ct, (first[^1].UpdateTime, first[^1].Id));
        Assert.AreEqual(3, next.Count);
        Assert.AreEqual(3L, next[0].Id);
        Assert.AreEqual(4L, next[1].Id);
        Assert.AreEqual(5L, next[2].Id);
        Assert.AreEqual(first[^1].UpdateTime.AddTicks(10), next[^1].UpdateTime);
    });

    /// <summary>高频心跳不挤出重放，恢复仅允许一个请求推进且不得丢失上批计数。</summary>
    [TestMethod]
    public Task ReplayHistoryAndAtomicResume() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var setup = new NpgsqlCommand("""
            INSERT INTO sys_article_job(kind,status,from_id,to_id,last_id,succeeded,skipped,storage_failures,last_error)
                VALUES ('replay','paused',5,20,8,3,1,5,'重放存储失败'),('replay','completed',1,2,2,2,0,0,NULL);
            INSERT INTO sys_article_job(kind,status,from_id,to_id,create_time,next_attempt_at,storage_failures)
                VALUES ('replay','queued',21,22,now()-interval '1 hour',now()+interval '1 minute',1);
            INSERT INTO sys_article_job(kind,status,pending_count) SELECT 'incremental','completed',0 FROM generate_series(1,101);
            """, db);
        await setup.ExecuteNonQueryAsync(ct);
        const string history = "/api/article-jobs/history?";
        var second = await client.GetFromJsonAsync<PageResponse<ArticleJobView>>(history + "kind=replay&pageSize=2&page=2", ct);
        Assert.AreEqual(3L, second!.Total);
        Assert.AreEqual(1L, second.Items.Single().Id);
        var data = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.AreEqual(1L, data!.PausedJobs);
        Assert.AreEqual(1L, data.RetryingJobs);
        Assert.IsNotNull(data.OldestQueuedAt);
        Assert.IsTrue(data.Alerts.Any(a => a.Contains("已暂停", StringComparison.Ordinal)));
        Assert.IsTrue(data.Alerts.Any(a => a.Contains("等待重试", StringComparison.Ordinal)));
        Assert.IsTrue(data.Alerts.Any(a => a.Contains("长时间未完成", StringComparison.Ordinal)));
        foreach (var invalid in InvalidJobFilters)
        {
            using var response = await client.GetAsync(history + invalid, ct);
            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using var absent = await client.PostAsync("/api/article-jobs/999/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.NotFound, absent.StatusCode);
        var responses = await Task.WhenAll(client.PostAsync("/api/article-jobs/1/resume", null, ct),
            client.PostAsync("/api/article-jobs/1/resume", null, ct));
        using var success = responses.Single(r => r.StatusCode == HttpStatusCode.NoContent);
        using var conflict = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        var result = await client.GetFromJsonAsync<PageResponse<ArticleJobView>>(history + "kind=replay&status=queued&id=1", ct);
        var job = result!.Items.Single();
        Assert.AreEqual((8L, 3L, 1L, 0), (job.LastId, job.Succeeded, job.Skipped!.Value, job.StorageFailures));
        Assert.IsNull(job.LastError);
        Assert.IsNull(job.NextAttemptAt);
    });

    /// <summary>失败重试、配置编辑、原文覆盖与解析器失配必须各自独立可见。</summary>
    [TestMethod]
    public Task FreshnessAndCurrentInputs() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        async Task Sql(string sql)
        {
            await using var command = new NpgsqlCommand(sql, db);
            await command.ExecuteNonQueryAsync(ct);
        }
        await Sql("""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule,create_time)
            VALUES (1,'小时','s','d','{"enabled":true,"interval_seconds":3600}',now()-interval '8 days'),
                   (1,'双周','s','d','{"enabled":true,"interval_seconds":1209600}',now()-interval '8 days'),
                   (1,'每月','s','d',jsonb_build_object('enabled',true,'timezone','UTC',
                       'cron','0 0 '||extract(day FROM now() AT TIME ZONE 'UTC')::int||' * *'),now()-interval '2 days');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,exec_status,create_time)
            VALUES (1,'a','s','abc','d','failed',now()-interval '7 days');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,create_time,update_time)
            VALUES (1,1,'a','https://www.stats.gov.cn/','stats.zxfb.detail','raw',now()-interval '7 days',now()-interval '7 days');
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status)
            SELECT id,update_time,'stats.zxfb',1,fetch_url,'历史','旧正文','success' FROM data_detail;
            INSERT INTO sys_task(node_id,task_type,task_detail,status,update_time)
                VALUES (gen_random_uuid(),'channel_round','{"channel_id":1}','pushed',now()-interval '1 hour'),
                       (gen_random_uuid(),'channel_round','{"channel_id":2}','abandoned',now());
            """);
        // 仅解析器换代就应显示待加工，旧结果仍可供核对，不能冒充当前产出。
        var previous = (await client.GetFromJsonAsync<ArticleView>("/api/articles/1", ct))!;
        Assert.AreEqual("pending", previous.InputState);
        Assert.AreEqual("旧正文", previous.Body);
        Assert.AreEqual(1L, (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.WaitingArticles);
        await Sql("UPDATE processed_article SET parser_version=2 WHERE detail_id=1");
        Assert.AreEqual("current", (await client.GetFromJsonAsync<ArticleView>("/api/articles/1", ct))!.InputState);
        await Sql("UPDATE channel SET update_time=now(); UPDATE data_source SET update_time=now(),exec_status='failed'");
        var data = (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!;
        var first = data.Channels[0];
        Assert.IsTrue(first.Stale);
        Assert.IsTrue(first.LastAttemptAt > first.LastSuccessAt);
        Assert.IsFalse(data.Channels[1].Stale);
        Assert.IsFalse(data.Channels[2].Stale);
        Assert.AreEqual(1L, first.InactiveTaskId);
        Assert.AreEqual(2L, data.Channels[1].AbandonedTaskId);
        await Sql("UPDATE sys_task SET status='success',update_time=now() WHERE id=1");
        var unchanged = (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.Channels[0];
        Assert.IsTrue(unchanged.LastSuccessfulRoundAt > first.LastSuccessAt);
        Assert.IsTrue(unchanged.Stale);
        Assert.AreEqual(first.LastAddedAt, unchanged.LastAddedAt);
        await Sql("UPDATE data_detail SET update_time=now(),raw='changed'");
        data = (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!;
        Assert.IsFalse(data.Channels[0].Stale);
        Assert.AreEqual(first.LastAddedAt, data.Channels[0].LastAddedAt);
        Assert.IsTrue(data.Channels[0].LastSuccessAt > first.LastSuccessAt);
        Assert.AreEqual(1L, data.WaitingArticles);
        var article = (await client.GetFromJsonAsync<ArticleView>("/api/articles/1", ct))!;
        Assert.AreEqual("pending", article.InputState);
        Assert.AreEqual("旧正文", article.Body);
        await Sql("UPDATE data_detail SET adapter='unknown'");
        var items = await client.GetFromJsonAsync<PageResponse<ArticleView>>("/api/articles", ct);
        Assert.AreEqual("unsupported", items!.Items.Single().InputState);
        Assert.AreEqual(1L, (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.UnsupportedDetails);
    });

    /// <summary>核对空渠道、已建单和终结后的持久化进度与持有者。</summary>
    [TestMethod]
    public Task UncertainRoundReadsProgressAndOwner() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var setup = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'样例','s','d');
            """, db);
        await setup.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<ITaskRepository>();
        var empty = await store.RecoverRoundAsync(1, ct);
        Assert.IsNull(empty.LastRunAt);
        Assert.IsNull(empty.ActiveId);
        var task = await store.InsertAsync(new SysTaskInsert(Guid.NewGuid(), "channel_round",
            """{"channel_id":1}""", "pushing", "{}", 1), ct);
        var held = await store.RecoverRoundAsync(1, ct);
        Assert.AreEqual(task.CreateTime, held.LastRunAt);
        Assert.AreEqual(task.Id, held.ActiveId);
        Assert.IsTrue(await store.TryCancelAsync(task.Id, "测试释放", ct));
        var released = await store.RecoverRoundAsync(1, ct);
        Assert.IsNull(released.ActiveId);
        Assert.AreEqual(task.CreateTime, released.LastRunAt);
    });

    /// <summary>进度仍在更新的长任务也必须进对账页，到期后原代次无法重派。</summary>
    [TestMethod]
    public Task RuntimeDeadlineIsIndependentOfProgress() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var setup = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra,create_time)
                VALUES (gen_random_uuid(),'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1,"max_runtime_seconds":10}',
                    'running','{"dispatch_token":"first"}',now()-interval '2 minutes');
            """, db);
        await setup.ExecuteNonQueryAsync(ct);
        var store = services.GetRequiredService<ITaskRepository>();
        var now = await store.GetDatabaseUtcNowAsync(ct);
        var expired = (await store.FindStaleAsync(now.AddDays(-1), 10, ct, observedAt: now)).Single();
        Assert.IsFalse(await store.TryRedispatchAsync(expired, Guid.NewGuid(), "second", ct));
        await services.GetRequiredService<KSpider.Admin.Reconciliation.IReconciliationService>().ReconcileStaleTasksAsync(ct);
        Assert.AreEqual("abandoned", (await store.GetAsync(expired.Id, ct))!.Status);
        Assert.IsFalse(await store.TryAbandonAsync(expired, "过期快照", ct));
    });

    /// <summary>即使数据库能连接且唯一键齐全，也要在缺失心跳列时阻止服务启动。</summary>
    [TestMethod]
    public Task MissingJobColumnFailsBeforeServing() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        var store = services.GetRequiredService<PostgresOperationsRepository>();
        await store.CheckSchemaAsync(ct);
        await using var change = new NpgsqlCommand("ALTER TABLE sys_article_job DROP COLUMN pending_count", db);
        await change.ExecuteNonQueryAsync(ct);
        var failure = await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => store.CheckSchemaAsync(ct));
        StringAssert.Contains(failure.InnerException!.Message, "sys_article_job.pending_count");
    });

    /// <summary>节点上线与原文查询依赖的列不在探活查询内，启动时应独立阻断结构漂移。</summary>
    [TestMethod]
    [DataRow("ALTER TABLE sys_node RENAME node_type TO obsolete", "sys_node.node_type")]
    [DataRow("ALTER TABLE data_source RENAME data_status TO obsolete", "data_source.data_status")]
    [DataRow("ALTER TABLE data_source RENAME pending_since TO obsolete", "data_source.pending_since")]
    [DataRow("ALTER TABLE data_source RENAME retry_queued_at TO obsolete", "data_source.retry_queued_at")]
    [DataRow("ALTER TABLE processed_article DROP COLUMN published_at", "processed_article.published_at")]
    [DataRow("ALTER TABLE data_detail DROP COLUMN data_status", "data_detail.data_status")]
    [DataRow("ALTER TABLE channel_category ALTER COLUMN sort_no TYPE bigint", "channel_category.sort_no")]
    [DataRow("ALTER TABLE crawler_adapter DROP COLUMN parser_code", "crawler_adapter.parser_code")]
    [DataRow("ALTER TABLE channel DROP CONSTRAINT channel_uk", "channel")]
    public Task MissingReadOrWriteDependencyRejectsStartup(string sql, string name) =>
        WithConsoleAsync(async (_, db, services, ct) =>
        {
            var store = services.GetRequiredService<PostgresOperationsRepository>();
            await store.CheckSchemaAsync(ct);
            await using var change = new NpgsqlCommand(sql, db);
            await change.ExecuteNonQueryAsync(ct);
            var failure = await Assert.ThrowsExactlyAsync<KSpider.Admin.Repository.Exceptions.KDbException>(() => store.CheckSchemaAsync(ct));
            StringAssert.Contains(failure.InnerException!.Message, name);
        });

    /// <summary>旧报告截断触顶次数，退避不改等待起点，积压清空和预算恢复后消除对应信号。</summary>
    [TestMethod]
    public Task DiscoveryPressureTracksReportsAndOriginalWait() => WithConsoleAsync(async (client, db, _, ct) =>
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('追新','track');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'追新','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,exec_status,create_time,pending_since,retry_queued_at)
            VALUES (1,'a','s','abc','d','success','2020-01-01Z',null,null),
                (1,'b','s','abc','d','pending','2022-01-01Z','2025-01-01Z',null),
                (1,'c','s','abc','d','failed','2023-01-01Z','2024-01-01Z',now()),
                (1,'d','s','abc','d','pending','2024-06-01Z',null,null);
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            SELECT gen_random_uuid(),'channel_round','{"channel_id":1}','success',
                CASE WHEN n=2 THEN '{"discovered":1}'::jsonb
                     ELSE '{"discovered":25,"discovery_limit_hit":true,"unlisted":5,"scan_capped":true}'::jsonb END
            FROM generate_series(1,5) n ORDER BY n;
            """, db);
        await command.ExecuteNonQueryAsync(ct);
        var ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(ops);
        var channel = ops.Channels.Single();
        Assert.AreEqual((5L, true, 3L), (channel.Unlisted, channel.ScanCapped, channel.DiscoveryLimitStreak));
        Assert.AreEqual(new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), channel.OldestPendingAt);
        string[] messages = ["5 个新链接未保存", "已达扫描上限", "连续 3 轮达到列表保存上限"];
        foreach (var message in messages)
        {
            Assert.IsTrue(ops.Alerts.Any(a => a.Contains(message, StringComparison.Ordinal)), message);
        }

        command.CommandText = """
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (gen_random_uuid(),'channel_round','{"channel_id":1}','success','{"discovered":1,"discovery_limit_hit":false}');
            UPDATE data_source SET exec_status='success',pending_since=null,retry_queued_at=null WHERE record_key<>'d';
            """;
        await command.ExecuteNonQueryAsync(ct);
        ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(ops);
        channel = ops.Channels.Single();
        Assert.AreEqual((0L, false, 0L), (channel.Unlisted, channel.ScanCapped, channel.DiscoveryLimitStreak));
        Assert.AreEqual(new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc), channel.OldestPendingAt);
        foreach (var message in messages)
        {
            Assert.IsFalse(ops.Alerts.Any(a => a.Contains(message, StringComparison.Ordinal)), message);
        }
        command.CommandText = "UPDATE data_source SET exec_status='success' WHERE record_key='d'";
        await command.ExecuteNonQueryAsync(ct);
        ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNull(ops!.Channels.Single().OldestPendingAt);
    });

    /// <summary>故障分页只指向当前版本，恢复和换版竞争时旧按钮不能恢复新故障。</summary>
    [TestMethod]
    public Task IncrementalFaultsAndRoundOutputAreVersioned() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule)
            VALUES (1,'测试','s','d','{"enabled":true,"interval_seconds":60}');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,extra)
            VALUES (1,'a','s','abc','d','{"wait_host":"www.stats.gov.cn"}');
            INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,create_time)
            SELECT 1,1,n::text,'https://www.stats.gov.cn/test','stats.zxfb.detail','abc',now()-interval '4 days'
            FROM generate_series(1,2) n;
            INSERT INTO sys_article_fault(detail_id,input_time,parser_code,parser_version,attempts,last_error)
            SELECT id,update_time,'stats.zxfb',2,5,'拒写' FROM data_detail ORDER BY id;
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (gen_random_uuid(),'channel_round','{"channel_id":1}','running',
                '{"discovered":16,"unique_links":14,"listed":5,"added":2,"updated":3}');
            """, db);
        await command.ExecuteNonQueryAsync(ct);
        var ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(ops);
        // 手动与自动建单都要优先补齐旧详情，但不能派给只满足旧域名的节点。
        var repository = services.GetRequiredService<IChannelRepository>();
        var manual = await repository.GetAsync(1, ct);
        var scheduled = (await repository.ListActiveForSchedulingAsync(ct)).Single();
        var ready = new NodeSnapshot(Guid.NewGuid(), "crawler", 1, DateTimeOffset.UtcNow,
            new HashSet<string> { "s", "d", "new.list", "new.detail" }, 1, new HashSet<string> { "www.stats.gov.cn" });
        var idle = ready with { NodeId = Guid.NewGuid(), RunningTasks = 0, AllowedHosts = new HashSet<string>() };
        var oldOnly = ready with { NodeId = Guid.NewGuid(), RunningTasks = 0, AdapterCodes = new HashSet<string> { "s", "d" } };
        var execution = new ChannelExecution(1, "new.list", "new.detail", "skip", null);
        foreach (var record in new[] { manual!, scheduled })
        {
            Assert.AreSame(ready, NodeSelector.Select([idle, ready, oldOnly], execution, record.Waiting));
            Assert.AreSame(idle, NodeSelector.Select([idle, oldOnly], execution, record.Waiting));
        }
        Assert.AreEqual(2L, ops.IncrementalFaults);
        Assert.IsTrue(ops.Alerts.Any(a => a.Contains("任务 #1", StringComparison.Ordinal)));
        var channel = ops.Channels.Single();
        Assert.IsTrue(channel.NoNewData);
        Assert.IsFalse(channel.Stale);
        Assert.AreEqual((1L, 16L, 14L, 5L, 2L, 3L), (channel.BlockedDetails, channel.Discovered, channel.UniqueLinks, channel.Listed, channel.Added, channel.Updated));
        var rows = await client.GetFromJsonAsync<ArticleFaultView[]>("/api/article-faults?after=1", ct);
        Assert.AreEqual(2L, rows!.Single().Id);
        command.CommandText = "UPDATE data_detail SET update_time=clock_timestamp() WHERE id=2";
        await command.ExecuteNonQueryAsync(ct);
        using var stale = await client.PostAsync("/api/article-faults/2/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        using var resumed = await client.PostAsync("/api/article-faults/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.NoContent, resumed.StatusCode);
        using var repeat = await client.PostAsync("/api/article-faults/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, repeat.StatusCode);
        Assert.IsEmpty((await client.GetFromJsonAsync<ArticleFaultView[]>("/api/article-faults", ct))!);
    });

    /// <summary>首屏失败也必须可见。只有当前输入且已经暂停的编号可以恢复。</summary>
    [TestMethod]
    public Task DetailFaultsRespectInputAndPauseState() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        await using var command = new NpgsqlCommand($$"""
            INSERT INTO channel_category(name,path) VALUES ('测试','test');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','s','d');
            INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,extra)
            SELECT 1,n::text,'s','abc','d','{"fail_count":2}' FROM generate_series(1,3) n;
            INSERT INTO sys_detail_fault(source_id,input_hash,attempts,last_error,next_attempt_at)
            SELECT s.id,{{DetailInputs.Hash}},CASE WHEN s.id=3 THEN 1 ELSE 5 END,'拒写',
                CASE WHEN s.id=3 THEN now()+interval '5 seconds' END FROM data_source s ORDER BY s.id;
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (gen_random_uuid(),'channel_round','{"channel_id":1}','run_failed',
                '{"completed_pages":0,"failed_page":1,"list_complete":false}');
            """, db);
        await command.ExecuteNonQueryAsync(ct);
        var ops = await client.GetFromJsonAsync<OperationsView>("/api/operations", ct);
        Assert.IsNotNull(ops);
        Assert.AreEqual(3L, ops.DetailFaults);
        Assert.AreEqual(3L, ops.Channels.Single().IsolatedDetails);
        Assert.IsTrue(ops.Alerts.Any(a => a.Contains("详情写入受阻 3", StringComparison.Ordinal)));
        var channel = ops.Channels.Single();
        Assert.AreEqual(0, channel.CompletedPages);
        Assert.AreEqual(1, channel.FailedPage);
        Assert.IsFalse(channel.ListComplete);
        Assert.IsNull(channel.ListStopReason);
        // 旧报告保留原字段。无法确认结果时不得投影成已失败的页码。
        command.CommandText = """
            UPDATE sys_task SET extra='{"list_complete":false,"completed_pages":0,"list_stop_reason":"unknown"}'
            """;
        await command.ExecuteNonQueryAsync(ct);
        var uncertain = (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.Channels.Single();
        Assert.AreEqual("unknown", uncertain.ListStopReason);
        Assert.IsNull(uncertain.FailedPage);
        var rows = await client.GetFromJsonAsync<DetailFaultView[]>("/api/detail-faults?after=1", ct);
        Assert.IsNotNull(rows);
        Assert.HasCount(2, rows);
        Assert.AreEqual(2L, rows[0].SourceId);
        Assert.IsNull(rows[0].NextAttemptAt);
        Assert.IsNotNull(rows[1].NextAttemptAt);
        command.CommandText = "UPDATE data_source SET raw='changed' WHERE id=2";
        await command.ExecuteNonQueryAsync(ct);
        using var invalid = await client.GetAsync("/api/detail-faults?after=-1", ct);
        Assert.AreEqual(HttpStatusCode.BadRequest, invalid.StatusCode);
        using var stale = await client.PostAsync("/api/detail-faults/2/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        using var waiting = await client.PostAsync("/api/detail-faults/3/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, waiting.StatusCode);
        using var resumed = await client.PostAsync("/api/detail-faults/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.NoContent, resumed.StatusCode);
        using var repeat = await client.PostAsync("/api/detail-faults/1/resume", null, ct);
        Assert.AreEqual(HttpStatusCode.Conflict, repeat.StatusCode);
        Assert.AreEqual(1L, (await client.GetFromJsonAsync<OperationsView>("/api/operations", ct))!.DetailFaults);
        Assert.AreEqual(3L, (await client.GetFromJsonAsync<DetailFaultView[]>("/api/detail-faults", ct))!.Single().Id);
        command.CommandText = "SELECT extra->>'fail_count' FROM data_source WHERE id=1";
        Assert.AreEqual("2", await command.ExecuteScalarAsync(ct));
    });

    /// <summary>两个独立管理端共享同一库，节点下行用已有测试替身接收。</summary>
    [TestMethod]
    public Task OverlappingAdminsRespectTaskAndProgress() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        WebApplication BuildIndependentAdmin()
        {
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration["Database:ConnectionString"] = db.ConnectionString;
            builder.Services.AddAdminServices(builder.Configuration);
            builder.Services.RemoveAll<IHostedService>();
            var nodes = new TestSupport.FakeNodeDirectory();
            nodes.Add(new NodeSnapshot(Guid.NewGuid(), "crawler", 0, DateTimeOffset.UtcNow,
                new HashSet<string> { "stats.zxfb.list", "stats.zxfb.detail" }, 1,
                new HashSet<string> { "www.stats.gov.cn" }));
            builder.Services.AddSingleton<INodeDirectory>(nodes);
            builder.Services.AddSingleton<INodeDispatcher>(new TestSupport.FakeNodeDispatcher());
            return builder.Build();
        }
        await using var a = BuildIndependentAdmin();
        await using var b = BuildIndependentAdmin();
        var left = a.Services.GetRequiredService<SchedulerLoop>();
        var right = b.Services.GetRequiredService<SchedulerLoop>();
        // 第三个管理端只在任务结束后参与竞争，排除非终态检查和竞争后缓存刷新的影响。
        await using var delayed = BuildIndependentAdmin();
        var stale = delayed.Services.GetRequiredService<SchedulerLoop>();
        await Task.WhenAll(left.ScanAsync(ct), right.ScanAsync(ct), stale.ScanAsync(ct));
        await using var command = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('调度','guard');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,schedule)
            VALUES (1,'调度','stats.zxfb.list','stats.zxfb.detail','{"enabled":true,"interval_seconds":600}');
            """, db);
        await command.ExecuteNonQueryAsync(ct);
        command.CommandText = "SELECT count(*) FROM sys_task WHERE task_detail->>'channel_id'='1'";
        await left.ScanAsync(ct);
        await left.ScanAsync(ct);
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));
        await right.ScanAsync(ct);
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));

        // 任务快速完成后仍要保护同一周期，不能只看非终态映射。
        async Task FinishAsync()
        {
            await using var finish = new NpgsqlCommand("UPDATE sys_task SET status='success' WHERE status='pushed'", db);
            await finish.ExecuteNonQueryAsync(ct);
        }
        await FinishAsync();
        await stale.ScanAsync(ct);
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));
        await right.ScanAsync(ct);
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));
        var manual = await right.RunChannelAsync(1, ct);
        Assert.IsNotNull(manual.TaskId);
        Assert.IsNull((await left.RunChannelAsync(1, ct)).TaskId);
        await FinishAsync();
        await left.ScanAsync(ct);
        Assert.AreEqual(2L, await command.ExecuteScalarAsync(ct));
        // 两个管理端对已到期的日历计划并发建单，锁后的新快照只能放行一次。
        // 选取 UTC 两小时前的整点，避免测试跨分或跨日时恰好进入下一次调度。
        await using var reset = new NpgsqlCommand("""
            UPDATE sys_task SET create_time=now()-interval '4 hours';
            UPDATE sys_channel_schedule SET last_run_at=now()-interval '4 hours';
            UPDATE channel SET schedule=jsonb_build_object('enabled',true,'timezone','UTC',
                'cron',to_char((now()-interval '2 hours') AT TIME ZONE 'UTC','"0 "FMHH24" * * *"')),
                update_time=now()-interval '4 hours';
            """, db);
        await reset.ExecuteNonQueryAsync(ct);
        await using var c = BuildIndependentAdmin();
        await using var d = BuildIndependentAdmin();
        await Task.WhenAll(c.Services.GetRequiredService<SchedulerLoop>().ScanAsync(ct),
            d.Services.GetRequiredService<SchedulerLoop>().ScanAsync(ct));
        Assert.AreEqual(3L, await command.ExecuteScalarAsync(ct));
        command.CommandText = "SELECT count(*) FROM sys_task WHERE status='pushed'";
        Assert.AreEqual(1L, await command.ExecuteScalarAsync(ct));
    });

    // 禁用调度循环，测试只观察显式写入的快照。销毁 Web 宿主后再回收本次创建的 schema。
    private static async Task WithConsoleAsync(Func<HttpClient, NpgsqlConnection, IServiceProvider, CancellationToken, Task> verify,
        Action<IServiceCollection>? configure = null)
    {
        var source = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_DB");
        if (string.IsNullOrWhiteSpace(source))
        {
            Assert.Inconclusive("需要有独立 schema 创建权限的 K_SPIDER_LIVE_DB");
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var schema = $"console_{Guid.NewGuid():N}";
        var db = new NpgsqlConnectionStringBuilder(source) { SearchPath = schema, Pooling = false };
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(ct);
        await using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", connection);
        await create.ExecuteNonQueryAsync(ct);
        try
        {
            foreach (var file in new[] { "001_business_tables.sql", "002_sys_tables.sql" })
            {
                var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", file), ct);
                await using var ddl = new NpgsqlCommand(sql, connection);
                await ddl.ExecuteNonQueryAsync(ct);
            }
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration["Database:ConnectionString"] = db.ConnectionString;
            builder.Services.AddAdminServices(builder.Configuration);
            builder.Services.RemoveAll<IHostedService>();
            configure?.Invoke(builder.Services);
            builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
            await using var app = builder.Build();
            app.UseAdminPipeline().MapAdminEndpoints().MapSpaFallback();
            await app.StartAsync(ct);
            try
            {
                using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                await verify(client, connection, app.Services, ct);
            }
            finally
            {
                await app.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", connection);
            await drop.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
