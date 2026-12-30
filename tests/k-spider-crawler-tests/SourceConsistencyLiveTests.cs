using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>同一主机同时提供要闻与快讯。保持原稿、地址和时间不变，只有详情编码能区分两种输入。</summary>
    [TestMethod]
    public async Task InlineRuleChangeInvalidatesFaultAndReplayMatchesIncremental()
    {
        await CaptureFlashAfterChannelEditAsync();
        var raw = await ScalarAsync<byte[]>("SELECT raw FROM data_detail WHERE id=1");
        Assert.IsTrue(InlineFlashTests.Page("thsFlash", 1).AsSpan().IndexOf(raw) >= 0);
        var stamp = await ScalarAsync<DateTime>("SELECT update_time FROM data_detail WHERE id=1");

        await PauseOldArticleRuleAsync();
        await CheckFaultAfterRuleChangeAsync();

        await using var worker = new TestService("process", _connectionString, "--watch", "1", "--limit", "100");
        await UntilAsync("快讯增量覆盖旧版并清理隔离", """
            SELECT count(*)=2 AND NOT EXISTS(SELECT FROM sys_article_fault) FROM processed_article
            WHERE detail_id IN (1,2) AND parser_code='ths.flash' AND parser_version=1 AND status='success'
            """);
        var original = JsonElement.Parse(raw);
        Assert.AreEqual(original.GetProperty("digest").GetString()!.Trim(),
            await ScalarAsync<string>("SELECT body FROM processed_article WHERE detail_id=1"));

        // 仅排除本次写入时间。先污染标题，防止重放跳过已成功的行也能得到相等的结果。
        const string article = """
            SELECT jsonb_agg(to_jsonb(a)-'update_time' ORDER BY detail_id)::text
            FROM processed_article a WHERE detail_id IN (1,2)
            """;
        var incremental = await ScalarAsync<string>(article);
        await ExecuteAsync("""
            UPDATE processed_article SET title='重放前标记' WHERE detail_id IN (1,2);
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,2)
            """);
        await UntilAsync("按新规则重放同一原稿", """
            SELECT EXISTS(SELECT FROM sys_article_job WHERE kind='replay' AND status='completed' AND succeeded=2)
            """);
        Assert.AreEqual(incremental, await ScalarAsync<string>(article));
        CollectionAssert.AreEqual(raw, await ScalarAsync<byte[]>("SELECT raw FROM data_detail WHERE id=1"));
        Assert.AreEqual(stamp, await ScalarAsync<DateTime>("SELECT update_time FROM data_detail WHERE id=1"));
        // 快讯的请求地址是列表页，条目中的稿件链接只用于生成键。
        Assert.AreEqual(RuleTests.Preset("thsFlash").Crawl!.Page(1).AbsoluteUri,
            await ScalarAsync<string>("SELECT fetch_url FROM data_detail WHERE id=1"));
    }

    /// <summary>派发后改成同域要闻。历史任务仍应只取快讯列表，并把每条原文直接写入详情。</summary>
    private async Task CaptureFlashAfterChannelEditAsync()
    {
        var flash = RuleTests.Preset("thsFlash");
        await SetSourceAsync(flash);
        var task = await StartFlashAsync(flash);
        await SetSourceAsync(RuleTests.Preset("ths"));
        await RunFlashAsync("thsFlash", task);
        Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));
        var stored = await ScalarAsync<string>("SELECT (task_detail->'execution')::text FROM sys_task");
        Assert.AreEqual(flash, JsonSerializer.Deserialize<ChannelExecution>(stored, ChannelExecution.Json));
        Assert.AreEqual(100L, await ScalarAsync<long>("""
            SELECT count(*) FROM data_source s JOIN data_detail d ON s.id=d.source_id
            WHERE s.adapter='ths.flash.list' AND s.detail_adapter='ths.flash.detail'
                AND d.adapter=s.detail_adapter AND d.raw=s.raw AND d.record_key=s.record_key
            """));
    }

    private async Task SetSourceAsync(ChannelExecution source)
    {
        await using var edit = new NpgsqlCommand("""
            UPDATE channel SET source_adapter=@source,detail_adapter=@detail,extra=@extra::jsonb,
                update_time=clock_timestamp() WHERE id=1
            """, _db);
        edit.Parameters.AddWithValue("source", source.SourceAdapter);
        edit.Parameters.AddWithValue("detail", source.DetailAdapter);
        edit.Parameters.AddWithValue("extra", JsonSerializer.Serialize(new { crawl = source.Crawl }, ChannelExecution.Json));
        Assert.AreEqual(1, await edit.ExecuteNonQueryAsync(_ct));
    }

    /// <summary>第一条要闻换版时拒写，第二条保留当前版本，验证只改适配器也能让增量预筛重新选中。</summary>
    private async Task PauseOldArticleRuleAsync()
    {
        await ExecuteAsync("""
            UPDATE data_detail SET adapter='web.html.detail' WHERE id IN (1,2);
            INSERT INTO processed_article(detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status)
            SELECT id,update_time,'ths.today',CASE WHEN id=1 THEN 1 ELSE 2 END,fetch_url,'旧标题','旧正文','success'
            FROM data_detail WHERE id IN (1,2);
            ALTER TABLE processed_article ADD CONSTRAINT reject_news
                CHECK (detail_id<>1 OR parser_code<>'ths.today' OR parser_version=1)
            """);
        await using (var worker = new TestService("process", _connectionString, "--watch", "1", "--limit", "100"))
        {
            await UntilAsync("要闻换版拒写", """
                SELECT EXISTS(SELECT FROM sys_article_fault WHERE detail_id=1 AND parser_code='ths.today' AND parser_version=2)
                """);
        }
        // 折叠退避等待，固定为可手动恢复的状态。
        await ExecuteAsync("UPDATE sys_article_fault SET attempts=5,next_attempt_at=NULL WHERE detail_id=1");
    }

    /// <summary>加工进程停止时核对列表、巡检和恢复接口，排除后台清理旧行导致的假阳性。</summary>
    private async Task CheckFaultAfterRuleChangeAsync()
    {
        var (rest, grpc) = LoopbackPorts();
        await using var admin = new TestService("admin", _connectionString, $"--Admin:Endpoints:RestPort={rest}",
            $"--Admin:Endpoints:GrpcPort={grpc}", "--Admin:Monitoring:IntervalSeconds=2");
        await UntilAsync("管理端就绪", "SELECT EXISTS(SELECT FROM sys_monitor_sample)");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{rest}/api/"),
        };
        var fault = (await http.GetFromJsonAsync<JsonElement>("article-faults", _ct)).EnumerateArray().Single();
        Assert.AreEqual(1L, fault.GetProperty("detailId").GetInt64());
        Assert.AreEqual(1L, (await http.GetFromJsonAsync<JsonElement>("operations", _ct)).GetProperty("incrementalFaults").GetInt64());

        var article = await ScalarAsync<long>("SELECT id FROM processed_article WHERE detail_id=2");
        Assert.AreEqual("current", (await http.GetFromJsonAsync<JsonElement>($"articles/{article}", _ct)).GetProperty("inputState").GetString());
        await ExecuteAsync("UPDATE data_detail SET adapter='ths.flash.detail' WHERE id IN (1,2)");
        Assert.AreEqual("pending", (await http.GetFromJsonAsync<JsonElement>($"articles/{article}", _ct)).GetProperty("inputState").GetString());
        Assert.AreEqual(0, (await http.GetFromJsonAsync<JsonElement>("article-faults", _ct)).GetArrayLength());
        Assert.AreEqual(0L, (await http.GetFromJsonAsync<JsonElement>("operations", _ct)).GetProperty("incrementalFaults").GetInt64());
        var id = fault.GetProperty("id").GetInt64();
        using var stale = await http.PostAsync($"article-faults/{id}/resume", null, _ct);
        Assert.AreEqual(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.AreEqual(id, await ScalarAsync<long>("SELECT id FROM sys_article_fault WHERE attempts=5"));
    }
}
