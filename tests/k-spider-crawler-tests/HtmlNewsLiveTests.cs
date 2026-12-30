using System.Net;
using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Common;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>每经使用同域 HTML 列表，验证真实渠道轮写入原文并保留发现时的规则。</summary>
    [TestMethod]
    public Task NbdPresetPersistsMatchingSourceAndDetail() =>
        CheckHtmlRoundAsync("nbd", "nbd_article_list_toutiao.html", "nbd_article_detail.html");

    /// <summary>证监会和同花顺共用 HTML 采集路径，各自按登记夹具核对列表与详情的原始字节。</summary>
    [TestMethod]
    [DataRow("csrc", "csrc_policy_list.html", "csrc_policy_detail.html")]
    [DataRow("ths", "ths_article_list_today.html", "ths_article_detail.html")]
    public Task NewsRoundPreservesSourceAndDetail(string code, string list, string detail) =>
        CheckHtmlRoundAsync(code, list, detail);

    /// <summary>仅替换外站响应，保留正式解析和入库流程，避免用预期结果拼装待测记录。</summary>
    private async Task CheckHtmlRoundAsync(string code, string list, string detail)
    {
        var task = await DispatchAsync("skip");
        var snapshot = RuleTests.Preset(code);
        var rule = snapshot.Crawl!;
        await using var command = new NpgsqlCommand("""
            UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
            """, _db);
        command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
        await command.ExecuteNonQueryAsync(_ct);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var page = await File.ReadAllBytesAsync(Path.Combine(root, list), _ct);
        var article = await File.ReadAllBytesAsync(Path.Combine(root, detail), _ct);
        var second = code == "ths" ? await File.ReadAllBytesAsync(Path.Combine(root, "ths_article_list_today_p2.html"), _ct) : null;
        var bindings = new ChannelBindings(_registry);
        var first = bindings.Rules(snapshot.SourceAdapter).Read(page, rule, rule.Page(1)).First();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var bytes = request.RequestUri == rule.Page(1) ? page :
                second != null && request.RequestUri == rule.Page(2) ? second :
                request.RequestUri == first.Address ? article : throw new InvalidOperationException("意外的文章地址");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host]));
        await new RoundEngine(bindings, gateway, _store).RunAsync(task, _ct);
        Assert.AreEqual(code == "ths" ? 3 : 2, handler.Calls);
        Assert.AreEqual(snapshot.SourceAdapter, await ScalarAsync<string>("SELECT adapter FROM data_source"));
        Assert.AreEqual(RecordKey.Create("web", 1, first.Address, null), await ScalarAsync<string>("SELECT record_key FROM data_source"));
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual(rule.ListUrl, await ScalarAsync<string>("SELECT extra->'crawl'->>'list_url' FROM data_source"));
        Assert.AreEqual(first.Address.AbsoluteUri, await ScalarAsync<string>("SELECT fetch_url FROM data_detail"));
        CollectionAssert.AreEqual(first.Raw, await ScalarAsync<byte[]>("SELECT raw FROM data_source"));
        CollectionAssert.AreEqual(article, await ScalarAsync<byte[]>("SELECT raw FROM data_detail"));
    }

    /// <summary>复用同站的登记详情来检查选取地址，标题和正文匹配由同篇用例独立验证。</summary>
    [TestMethod]
    [DataRow("csrc", "csrc_policy_list.html", "csrc_policy_detail.html", "overwrite")]
    [DataRow("ths", "ths_article_list_today.html", "ths_article_detail.html", "overwrite")]
    [DataRow("csrc", "csrc_policy_list.html", "csrc_policy_detail.html", "skip")]
    public async Task ThreeRoundsSeparateUpdatesAndNewDetails(string code, string list, string detail, string mode)
    {
        var snapshot = RuleTests.Preset(code) with { WriteMode = mode };
        var rule = snapshot.Crawl!;
        var root = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var page = await File.ReadAllBytesAsync(Path.Combine(root, list), _ct);
        var article = await File.ReadAllBytesAsync(Path.Combine(root, detail), _ct);
        var second = code == "ths" ? await File.ReadAllBytesAsync(Path.Combine(root, "ths_article_list_today_p2.html"), _ct) : null;
        var bindings = new ChannelBindings(_registry);
        var parser = bindings.Rules(snapshot.SourceAdapter);
        var addresses = parser.Read(page, rule, rule.Page(1)).Select(row => row.Address).ToHashSet();
        if (second != null)
        {
            addresses.UnionWith(parser.Read(second, rule, rule.Page(2)).Select(row => row.Address));
        }
        var requests = new List<Uri>();
        var page2 = 0;
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var target = request.RequestUri!;
            byte[] raw;
            if (target == rule.Page(1))
            {
                raw = page;
            }
            else if (second != null && target == rule.Page(2))
            {
                page2++;
                raw = second;
            }
            else
            {
                Assert.IsTrue(addresses.Contains(target));
                requests.Add(target);
                raw = article;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(raw) };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains([rule.Page(1).Host]));
        var engine = new RoundEngine(bindings, gateway, _store);
        for (var pass = 0; pass < 3; pass++)
        {
            var task = await DispatchAsync(mode);
            await using var command = new NpgsqlCommand("UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb) WHERE id=@id", _db);
            command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
            command.Parameters.AddWithValue("id", task.Id);
            await command.ExecuteNonQueryAsync(_ct);
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            await engine.RunAsync(task, _ct);
            await ExecuteAsync("UPDATE sys_task SET status='success' WHERE status='running'");
        }
        var stored = await ScalarAsync<long>("SELECT count(*) FROM data_detail");
        var expected = mode == "skip" ? 3 : 1;
        Assert.AreEqual(code == "ths" ? 50 : 16, addresses.Count);
        Assert.AreEqual(0, page2);
        Assert.AreEqual(expected, requests.Distinct().Count());
        Assert.AreEqual((long)expected, stored);
        Assert.AreEqual((long)expected, await ScalarAsync<long>("SELECT sum((extra->>'added')::int) FROM sys_task"));
        Assert.AreEqual(3L - expected, await ScalarAsync<long>("SELECT sum((extra->>'updated')::int) FROM sys_task"));
        Assert.AreEqual(3L, await ScalarAsync<long>("SELECT sum((extra->>'listed')::int) FROM sys_task"));
        Assert.AreEqual(3, requests.Count);
    }
}
