using System.Net;
using System.Net.Http.Json;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>从真实 HTTP 验证文章、查询、影响预览、失败原因及缺失唯一键时的启动保护。</summary>
    [TestMethod]
    public Task OperationsPreviewNeverRemovesSourceAndQueuesExplicitRanges() => WithConsoleAsync(async (client, db, services, ct) =>
    {
        var store = services.GetRequiredService<PostgresSchemaCheck>();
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
}
