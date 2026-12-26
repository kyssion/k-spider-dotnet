using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Hosting;
using KSpider.Crawler.Kernel;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>只替换外站传输。对同一份完整首页重复发现，回填一篇有登记详情的稿件，经过正式加工与重放再读取。</summary>
    [TestMethod]
    [DataRow("wscn", "3782700", 10, "黑马", false)]
    [DataRow("eastmoney", "202609183878840472", 20, "美东时间", false)]
    [DataRow("wscn", "3782700", 10, "黑马", true)]
    [DataRow("eastmoney", "202609183878840472", 20, "美东时间", true)]
    public async Task JsonNewsRoundReplaysOnlyValidDetails(string name, string code, int unique, string keyword, bool mismatch)
    {
        var task = await DispatchAsync("skip");
        var preset = RuleTests.Preset(name);
        var rule = preset.Crawl! with { DiscoveryLimit = ChannelRound.ScanLimit };
        var snapshot = preset with { Crawl = rule };
        await using var command = new NpgsqlCommand("""
            UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
            WHERE id=@task
            """, _db);
        command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
        command.Parameters.AddWithValue("task", task.Id);
        await command.ExecuteNonQueryAsync(_ct);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var bindings = new ChannelBindings(_registry);
        var page = JsonNewsTests.Page(name);
        var row = bindings.Rules(snapshot.SourceAdapter).Read(page, rule, rule.Page(1))
            .First(x => x.Address.AbsolutePath.EndsWith("/" + code, StringComparison.Ordinal));
        // 先排入有登记详情的条目。完整首页继续使用同一个键，不能将它挤出本轮一个名额的回填预算。
        var round = await _store.LoadAsync(task, _ct);
        Assert.AreEqual(1, await _store.SaveListAsync(round, "web", [row], _ct));
        var raw = mismatch ? JsonNewsTests.Fixture("wscn_article_detail_paid") : JsonNewsTests.Article(name);
        Uri? address = null;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var target = request.RequestUri!;
            if (target != rule.Page(1))
            {
                Assert.AreEqual(row.Address.GetLeftPart(UriPartial.Path), target.GetLeftPart(UriPartial.Path));
                address = target;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(target == rule.Page(1) ? page : raw) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System,
            new CrawlDomains([.. new[] { rule.Page(1).Host, rule.DetailHost! }.Distinct()]));
        var engine = new RoundEngine(bindings, gateway, _store);
        if (mismatch)
        {
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => engine.RunAsync(task, _ct));
            Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_source WHERE exec_status='failed' AND extra->>'fail_count'='1'"));
            Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
            return;
        }
        await engine.RunAsync(task, _ct);
        Assert.AreEqual(2, handler.Calls);
        Assert.IsNotNull(address);
        Assert.AreEqual((long)unique, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual(snapshot.SourceAdapter, await ScalarAsync<string>("SELECT adapter FROM data_source WHERE exec_status='success'"));
        Assert.AreEqual(snapshot.DetailAdapter, await ScalarAsync<string>("SELECT adapter FROM data_detail"));
        Assert.AreEqual(address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        Assert.AreEqual(round.Key("web", row.Address), await ScalarAsync<string>("SELECT record_key FROM data_detail"));
        CollectionAssert.AreEqual(row.Raw, await ScalarAsync<byte[]>("SELECT raw FROM data_source WHERE exec_status='success'"));
        await using var worker = new TestService("process", _connectionString, "--watch", "1", "--limit", "10");
        await UntilAsync("新稿入库", "SELECT count(*)=1 FROM processed_article WHERE status='success'");
        var body = await ScalarAsync<string>("SELECT body FROM processed_article");
        Assert.Contains(keyword, body);
        await ExecuteAsync("INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',1,1)");
        await UntilAsync("重放完成", "SELECT EXISTS(SELECT FROM sys_article_job WHERE kind='replay' AND status='completed' AND succeeded=1)");
        Assert.AreEqual(body, await ScalarAsync<string>("SELECT body FROM processed_article"));
        CollectionAssert.AreEqual(raw, await ScalarAsync<byte[]>("SELECT raw FROM data_detail"));

        var (rest, grpc) = LoopbackPorts();
        await using var admin = new TestService("admin", _connectionString, $"--Admin:Endpoints:RestPort={rest}",
            $"--Admin:Endpoints:GrpcPort={grpc}", "--Admin:Monitoring:IntervalSeconds=2");
        await UntilAsync("管理端启动", "SELECT EXISTS(SELECT FROM sys_monitor_sample)");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{rest}/api/"),
        };
        var result = await http.GetFromJsonAsync<JsonElement>("articles?q=" + Uri.EscapeDataString(keyword), _ct);
        var item = result.GetProperty("items").EnumerateArray().Single();
        Assert.AreEqual("current", item.GetProperty("inputState").GetString());
        Assert.AreEqual(address.AbsoluteUri, item.GetProperty("sourceUrl").GetString());
        var article = await http.GetFromJsonAsync<JsonElement>("articles/" + item.GetProperty("id"), _ct);
        Assert.AreEqual(body, article.GetProperty("body").GetString());
        var quality = await http.GetFromJsonAsync<JsonElement>("operations/article-quality", _ct);
        var channel = quality.EnumerateArray().Single();
        Assert.AreEqual(unique, channel.GetProperty("sources").GetInt32());
        Assert.AreEqual(1, channel.GetProperty("readable").GetInt32());
        Assert.AreEqual(1m, channel.GetProperty("readableRate").GetDecimal());
    }
}
