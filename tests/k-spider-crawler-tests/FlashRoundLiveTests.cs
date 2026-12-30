using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Common;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    private async Task<Dispatch> StartFlashAsync(ChannelExecution snapshot)
    {
        var task = await DispatchAsync("skip");
        await using var sql = new NpgsqlCommand("""
            UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb,'batch_limit',@limit)
            WHERE id=@id
            """, _db);
        sql.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
        sql.Parameters.AddWithValue("limit", snapshot.Crawl!.BatchLimit!.Value);
        sql.Parameters.AddWithValue("id", task.Id);
        await sql.ExecuteNonQueryAsync(_ct);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        return task;
    }

    /// <summary>只替换 HTTP 响应。请求计数和路径共同约束两站均不能二次请求详情。</summary>
    private async Task RunFlashAsync(string name, Dispatch task, int first = 1)
    {
        var rule = RuleTests.Preset(name).Crawl!;
        var page = first;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var target = request.RequestUri!;
            Assert.IsTrue(page <= 2);
            if (name == "glh")
            {
                var expected = page == 1 ? rule.ListUrl : rule.Page(2694746).AbsoluteUri;
                Assert.StartsWith(expected + "&timestamp=", target.AbsoluteUri);
            }
            else
            {
                Assert.AreEqual(rule.Page(page), target);
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(InlineFlashTests.Page(name, page++)) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host]));
        await new RoundEngine(new ChannelBindings(_registry), gateway, _store).RunAsync(task, _ct);
        Assert.AreEqual(3 - first, handler.Calls);
    }

    /// <summary>重复轮不改原文。重放必须覆盖所有条目，并以文章接口核对已匹配的来源和发布时间。</summary>
    [TestMethod]
    [DataRow("glh", 30, "韩国股市三季度全球主要市场垫底", 1790748294L)]
    [DataRow("thsFlash", 100, "硅料硅片板块走高", 1790746750L)]
    public async Task FlashRoundWritesAndReplaysOriginalRows(string name, int total, string keyword, long published)
    {
        var snapshot = RuleTests.Preset(name);
        var task = await StartFlashAsync(snapshot);
        await RunFlashAsync(name, task);
        Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));
        Assert.IsTrue(await ScalarAsync<bool>($"""
            SELECT (extra->>'listed')::int={total} AND (extra->>'added')::int={total}
                AND (extra->>'list_complete')::boolean AND (extra->>'completed_pages')::int=2 FROM sys_task
            """));
        var stamp = await ScalarAsync<DateTime>("SELECT max(update_time) FROM data_detail");
        var repeat = await StartFlashAsync(snapshot);
        await RunFlashAsync(name, repeat);
        Assert.AreEqual(1, await _store.FinishAsync(repeat, null, _ct));
        Assert.AreEqual(stamp, await ScalarAsync<DateTime>("SELECT max(update_time) FROM data_detail"));
        Assert.AreEqual("0", await ScalarAsync<string>("SELECT extra->>'added' FROM sys_task ORDER BY id DESC LIMIT 1"));
        Assert.AreEqual((long)total, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual((long)total, await ScalarAsync<long>("""
            SELECT count(*) FROM data_detail d JOIN data_source s ON s.id=d.source_id
            WHERE d.record_key=s.record_key AND d.raw=s.raw AND d.adapter=s.detail_adapter
                AND s.exec_status='success' AND d.exec_status='success' AND d.write_mode='skip'
            """));
        var raw = await ScalarAsync<byte[]>("SELECT raw FROM data_detail WHERE id=1");
        Assert.IsTrue(InlineFlashTests.Page(name, 1).AsSpan().IndexOf(raw) >= 0);
        await using var worker = new TestService("process", _connectionString, "--watch", "1", "--limit", "100");
        await UntilAsync("快讯全量加工", $"SELECT count(*)={total} FROM processed_article WHERE status='success' AND published_at IS NOT NULL");
        var body = await ScalarAsync<string>("SELECT body FROM processed_article WHERE detail_id=1");
        // 格隆汇把标题与正文分开。同花顺的标题也在 digest 内，两个来源均逐字核对原文和标题。
        var input = JsonElement.Parse(raw);
        var link = input.GetProperty(name == "glh" ? "route" : "url").GetString()!;
        Assert.AreEqual(RecordKey.Create("web", 1, new Uri(link), null), await ScalarAsync<string>("SELECT record_key FROM data_detail WHERE id=1"));
        var title = await ScalarAsync<string>("SELECT title FROM processed_article WHERE detail_id=1");
        Assert.Contains(keyword, title);
        Assert.AreEqual(input.GetProperty("title").GetString(), title);
        Assert.AreEqual(input.GetProperty(name == "glh" ? "content" : "digest").GetString()!.Trim(), body);
        if (name == "glh")
        {
            Assert.AreEqual(4L, await ScalarAsync<long>("""
                SELECT count(*) FROM processed_article a JOIN data_detail d ON a.detail_id=d.id
                WHERE coalesce(convert_from(d.raw,'UTF8')::jsonb->>'title','')='' AND a.title=left(a.body,40)
                """));
        }
        await ExecuteAsync($"INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,{total})");
        await UntilAsync("快讯整段重放", $"SELECT EXISTS(SELECT FROM sys_article_job WHERE kind='replay' AND status='completed' AND succeeded={total})");
        Assert.AreEqual(body, await ScalarAsync<string>("SELECT body FROM processed_article WHERE detail_id=1"));
        CollectionAssert.AreEqual(raw, await ScalarAsync<byte[]>("SELECT raw FROM data_detail WHERE id=1"));
        var (rest, grpc) = LoopbackPorts();
        await using var admin = new TestService("admin", _connectionString, $"--Admin:Endpoints:RestPort={rest}",
            $"--Admin:Endpoints:GrpcPort={grpc}", "--Admin:Monitoring:IntervalSeconds=2");
        await UntilAsync("快讯质量巡检", "SELECT EXISTS(SELECT FROM sys_monitor_sample)");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{rest}/api/"),
        };
        var article = await http.GetFromJsonAsync<JsonElement>("articles?q=" + Uri.EscapeDataString(keyword), _ct);
        var match = article.GetProperty("items").EnumerateArray().Single(row => row.GetProperty("detailId").GetInt64() == 1);
        Assert.AreEqual("current", match.GetProperty("inputState").GetString());
        Assert.AreEqual(published, match.GetProperty("publishedAt").GetDateTimeOffset().ToUnixTimeSeconds());
        var quality = await http.GetFromJsonAsync<JsonElement>("operations/article-quality", _ct);
        Assert.AreEqual(total, quality.EnumerateArray().Single().GetProperty("readable").GetInt32());
    }

    /// <summary>第二页故障不丢已提交的第一页。游标重派只取第二页，页码重派从首页重新去重。</summary>
    [TestMethod]
    [DataRow("glh", 15)]
    [DataRow("thsFlash", 50)]
    public async Task FlashRoundResumesAfterPageRollback(string name, int size)
    {
        var task = await StartFlashAsync(RuleTests.Preset(name));
        await ExecuteAsync($"ALTER TABLE data_detail ADD CONSTRAINT fail_second CHECK (source_id<>{size + 2})");
        var failure = await Assert.ThrowsExactlyAsync<KDbException>(() => RunFlashAsync(name, task));
        Assert.IsTrue(failure.RolledBack);
        Assert.AreEqual((long)size, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual((long)size, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT extra->>'completed_pages'='1' AND extra->>'failed_page'='2' AND extra->>'list_stop_reason'='write_error'
            FROM sys_task
            """));
        if (name == "glh")
        {
            Assert.AreEqual("2694746", await ScalarAsync<string>("SELECT extra->>'live_cursor' FROM sys_task"));
        }
        await ExecuteAsync("""
            ALTER TABLE data_detail DROP CONSTRAINT fail_second;
            UPDATE sys_task SET status='pushed',extra=extra||'{"dispatch_token":"second"}'::jsonb
            """);
        var retry = task with { Token = "second" };
        Assert.IsTrue(await _store.ClaimAsync(retry, _ct));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _store.LoadAsync(task, _ct));
        await RunFlashAsync(name, retry, name == "glh" ? 2 : 1);
        Assert.AreEqual(2L * size, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.IsTrue(await ScalarAsync<bool>($"SELECT extra->>'added'='{2 * size}' AND extra->>'list_complete'='true' FROM sys_task"));
        if (name == "glh")
        {
            Assert.AreEqual("0", await ScalarAsync<string>("SELECT extra->>'live_cursor' FROM sys_task"));
            await ExecuteAsync("UPDATE sys_task SET status='pushed'");
            Assert.IsTrue(await _store.ClaimAsync(retry, _ct));
            await RunFlashAsync(name, retry, 3);
        }
    }
}
