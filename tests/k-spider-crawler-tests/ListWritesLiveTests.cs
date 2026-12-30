using System.Net;
using System.Text.Json;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Common;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Execution;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>统计局旧入口和声明式规则必须为同一份夹具生成相同的历史资源键和详情键。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task StatsRuleKeepsNativeKey(bool useRule)
    {
        using var handler = new ReleaseTests.ResponseHandler(request => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(ReleaseTests.Fixture(request.RequestUri == ReleaseList.Home ? "list" : "detail")),
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System, new CrawlDomains());
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        var task = await DispatchAsync("skip");
        if (useRule)
        {
            var rule = new CrawlRule(ReleaseList.Home.AbsoluteUri, "div.list-content ul li", "a", "div.trs_editor_view");
            var snapshot = new ChannelExecution(1, "stats.zxfb.list", "stats.zxfb.detail", "skip", rule);
            await using var command = new NpgsqlCommand("""
                UPDATE sys_task SET task_detail=task_detail || jsonb_build_object('execution',@snapshot::jsonb)
                WHERE id=@id
                """, _db);
            command.Parameters.AddWithValue("snapshot", JsonSerializer.Serialize(snapshot, ChannelExecution.Json));
            command.Parameters.AddWithValue("id", task.Id);
            await command.ExecuteNonQueryAsync(_ct);
        }
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        await engine.RunAsync(task, _ct);
        var expected = RecordKey.Create("stats.zxfb", 1, First().Address, null);
        Assert.AreEqual(expected, await ScalarAsync<string>("SELECT record_key FROM data_source"));
        Assert.AreEqual(expected, await ScalarAsync<string>("SELECT record_key FROM data_detail"));
        Assert.AreEqual(2, handler.Calls);
    }

    /// <summary>任务统计拒写发生在列表插入之后。三种模式的资源、统计与页进度都要回到批前状态。</summary>
    [TestMethod]
    [DataRow("skip")]
    [DataRow("overwrite")]
    [DataRow("append")]
    public async Task RejectedPageReportRollsBackSources(string mode)
    {
        var task = await DispatchAsync(mode);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var progress = new PageProgress(1, 1, false, true);
        await ExecuteAsync("ALTER TABLE sys_task ADD CONSTRAINT reject_page CHECK (NOT (extra ? 'completed_pages'))");
        var error = await Assert.ThrowsExactlyAsync<KDbException>(() =>
            _store.SaveListAsync(round, "stats.zxfb", [First()], _ct, progress: progress));
        Assert.IsTrue(error.RolledBack);
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT extra='{\"dispatch_token\":\"initial\"}'::jsonb FROM sys_task"));
        await ExecuteAsync("ALTER TABLE sys_task DROP CONSTRAINT reject_page");
        Assert.AreEqual(1, await _store.SaveListAsync(round, "stats.zxfb", [First()], _ct, progress: progress));
        Assert.AreEqual(1L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        Assert.IsTrue(await ScalarAsync<bool>("""
            SELECT extra @> '{"completed_pages":1,"listed":1,"list_complete":true}' FROM sys_task
            """));
    }

    /// <summary>覆盖相同字节仍退避；真实换版后再变回原值不复活旧编号。统计拒写必须整笔回滚。</summary>
    [TestMethod]
    public async Task OverwriteInvalidatesOnlyChangedInputsAndTaskFailuresRollBack()
    {
        var task = await DispatchAsync("overwrite");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var row = First();
        var detail = ReleaseTests.Fixture("detail");
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var resource = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(resource);
        await ExecuteAsync("ALTER TABLE data_detail ADD CONSTRAINT reject_detail CHECK (source_id<>1)");
        Assert.IsFalse(await _store.SaveDetailAsync(task, resource, row.Address, detail, _ct));
        await ExecuteAsync("UPDATE sys_detail_fault SET attempts=5,next_attempt_at=NULL");
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        Assert.IsNull(await _store.TakeAsync(round, _ct));
        var replacement = new ReleaseParser().ReadList(ReleaseTests.Fixture("list"))[1];
        await _store.SaveListAsync(round, "stats.zxfb", [row with { Raw = replacement.Raw }], _ct);
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var restored = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(restored);
        await ExecuteAsync("""
            ALTER TABLE data_detail DROP CONSTRAINT reject_detail;
            ALTER TABLE sys_task ADD CONSTRAINT reject_stats CHECK (NOT (extra ? 'added'));
            """);
        await Assert.ThrowsExactlyAsync<KDbException>(() => _store.SaveDetailAsync(task, restored, row.Address, detail, _ct));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_detail_fault"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual("running", await ScalarAsync<string>("SELECT exec_status FROM data_source"));
    }

    /// <summary>同一任务的重派和新一轮采集有不同的去重边界，三种写入模式分别核对。</summary>
    [TestMethod]
    [DataRow("skip", 1)]
    [DataRow("overwrite", 1)]
    [DataRow("append", 2)]
    public async Task ReplayAndNextWindowPreserveModeAndWatermark(string mode, int expected)
    {
        var row = First();
        var detail = ReleaseTests.Fixture("detail");
        var initial = await DispatchAsync(mode);
        DateTime firstUpdate = default;
        for (var pass = 0; pass < 3; pass++)
        {
            var task = pass == 2 ? await DispatchAsync(mode) : initial;
            if (pass == 1)
            {
                // 模拟已提交内容但未提交终态时重派同一任务。
                await ExecuteAsync("""UPDATE sys_task SET status='pushed',extra='{"dispatch_token":"again"}'""");
                task = task with { Token = "again" };
            }
            Assert.IsTrue(await _store.ClaimAsync(task, _ct));
            var round = await _store.LoadAsync(task, _ct);
            var changed = await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
            var resource = await _store.TakeAsync(round, _ct);
            if (pass == 0 || mode == "overwrite" || mode == "append" && pass == 2)
            {
                Assert.AreEqual(1, changed);
                Assert.IsNotNull(resource);
                Assert.AreEqual(mode, resource.Mode);
                CollectionAssert.AreEqual(row.Raw, resource.Raw);
                await _store.SaveDetailAsync(task, resource, row.Address, detail, _ct);
            }
            else
            {
                Assert.AreEqual(0, changed);
                Assert.IsNull(resource);
            }
            var updated = await ScalarAsync<DateTime>("SELECT max(update_time) FROM data_detail");
            if (pass == 0)
            {
                firstUpdate = updated;
                continue;
            }
            Assert.AreEqual(mode == "overwrite" || mode == "append" && pass == 2, updated > firstUpdate);
            Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));
        }

        Assert.AreEqual(expected, await ScalarAsync<int>("SELECT count(*)::int FROM data_source"));
        Assert.AreEqual(expected, await ScalarAsync<int>("SELECT count(*)::int FROM data_detail"));
        Assert.AreEqual(expected, await ScalarAsync<int>("""
            SELECT count(*)::int FROM data_detail d JOIN data_source s ON d.source_id=s.id
            WHERE s.exec_status='success' AND d.channel_id=s.channel_id AND d.write_mode=s.write_mode
              AND d.record_key=s.record_key AND d.adapter=s.detail_adapter
            """));
        CollectionAssert.AreEqual(detail, await ScalarAsync<byte[]>("SELECT raw FROM data_detail ORDER BY update_time,id LIMIT 1"));
    }

    /// <summary>跳过旧键时仍应写满新条目配额，同一时间戳下按编号续读。</summary>
    [TestMethod]
    public async Task SkipContinuesBeyondExistingKeysAndWatermarkOrdersEqualTimestamps()
    {
        var items = new ReleaseParser().ReadList(ReleaseTests.Fixture("list"));
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        Assert.AreEqual(1, await _store.SaveListAsync(round, "stats.zxfb", items, _ct));
        Assert.AreEqual(1, await _store.FinishAsync(task, null, _ct));

        var next = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(next, _ct));
        await ExecuteAsync("""UPDATE sys_task SET task_detail=task_detail || '{"batch_limit":2}' WHERE status='running'""");
        var second = await _store.LoadAsync(next, _ct);
        Assert.AreEqual(2, await _store.SaveListAsync(second, "stats.zxfb", items, _ct));
        Assert.AreEqual(3L, await ScalarAsync<long>("SELECT count(*) FROM data_source"));
        // 同批两个时间戳相同，跨页按双键继续必须能取到第三条。
        var remaining = await ScalarAsync<byte[]>("""
            SELECT raw FROM data_source WHERE (update_time,id) >
              (SELECT update_time,id FROM data_source ORDER BY update_time,id OFFSET 1 LIMIT 1)
            ORDER BY update_time,id LIMIT 1
            """);
        CollectionAssert.AreEqual(items[2].Raw, remaining);
        Assert.IsTrue(await ScalarAsync<bool>("SELECT count(DISTINCT update_time)=1 FROM data_source WHERE id>1"));
    }
}
