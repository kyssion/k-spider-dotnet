using System.Net;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Engine;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Crawler.Tests;

public sealed partial class RoundLiveTests
{
    /// <summary>详情拒写后归还资源或登记隔离再次失败。内容重试数和队列位置必须一起回滚。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DetailRejectionSurvivesFailedRecovery(bool requeue)
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var row = First();
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var source = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(source);
        await ExecuteAsync("""
            UPDATE data_source SET extra='{"fail_count":2}';
            ALTER TABLE data_detail ADD CONSTRAINT reject_detail CHECK (source_id<>1);
            CREATE FUNCTION reject_isolation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE SQLSTATE '22012' USING MESSAGE='隔离登记内容不可输出'; END $$
            """);
        await ExecuteAsync(requeue
            ? "CREATE TRIGGER reject_isolation BEFORE UPDATE ON data_source FOR EACH ROW EXECUTE FUNCTION reject_isolation()"
            : "CREATE TRIGGER reject_isolation BEFORE INSERT ON sys_detail_fault FOR EACH ROW EXECUTE FUNCTION reject_isolation()");

        var error = await Assert.ThrowsExactlyAsync<KDbException>(() =>
            _store.SaveDetailAsync(task, source, row.Address, ReleaseTests.Fixture("detail"), _ct));
        Assert.IsTrue(error.RolledBack);
        Assert.AreEqual("23514", (error.GetBaseException() as PostgresException)?.SqlState);
        var failure = Assert.IsInstanceOfType<FailureRecordingException>(error.InnerException);
        var recording = Assert.IsInstanceOfType<PostgresException>(failure.RecordingError);
        Assert.AreEqual("22012", recording.SqlState);
        Assert.DoesNotContain(recording.MessageText, error.ToString());
        Assert.DoesNotContain(error.GetBaseException().Message, error.ToString());
        Assert.IsTrue(await ScalarAsync<bool>("SELECT exec_status='running' AND extra->>'fail_count'='2' FROM data_source"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_detail_fault"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT NOT (extra ? 'added' OR extra ? 'updated') FROM sys_task"));

        await ExecuteAsync(requeue ? "DROP TRIGGER reject_isolation ON data_source" : "DROP TRIGGER reject_isolation ON sys_detail_fault");
        // 已失去资源时只存在一个拒写错误，不能把它自身当成登记失败。
        await ExecuteAsync("UPDATE data_source SET exec_status='pending'");
        var missed = await Assert.ThrowsExactlyAsync<KDbException>(() =>
            _store.SaveDetailAsync(task, source, row.Address, ReleaseTests.Fixture("detail"), _ct));
        Assert.AreEqual("23514", Assert.IsInstanceOfType<PostgresException>(missed.InnerException).SqlState);
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_detail_fault"));

        await ExecuteAsync("UPDATE data_source SET exec_status='running'");
        Assert.IsFalse(await _store.SaveDetailAsync(task, source, row.Address, ReleaseTests.Fixture("detail"), _ct));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT attempts=1 AND last_error LIKE '%23514%' FROM sys_detail_fault"));
    }

    /// <summary>在同一条详情插入语句分别模拟数据异常、显式拒写与序列化失败，只有前两者允许局部回滚。</summary>
    [TestMethod]
    [DataRow("22001", true)]
    [DataRow("P0001", true)]
    [DataRow("40001", false)]
    public async Task OnlyRowRejectionsCreateDetailFaults(string state, bool isolated)
    {
        var task = await DispatchAsync("skip");
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var round = await _store.LoadAsync(task, _ct);
        var row = First();
        await _store.SaveListAsync(round, "stats.zxfb", [row], _ct);
        var source = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(source);
        // 预置内容失败次数，核对存储故障既不扣次也不清零。
        await ExecuteAsync($$"""
            UPDATE data_source SET extra='{"fail_count":2}';
            CREATE FUNCTION reject_detail() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN RAISE SQLSTATE '{{state}}'; END $$;
            CREATE TRIGGER rejected BEFORE INSERT ON data_detail FOR EACH ROW EXECUTE FUNCTION reject_detail();
            """);
        Task<bool> WriteAsync() => _store.SaveDetailAsync(task, source, row.Address, ReleaseTests.Fixture("detail"), _ct);
        if (isolated)
        {
            Assert.IsFalse(await WriteAsync());
            Assert.AreEqual("pending", await ScalarAsync<string>("SELECT exec_status FROM data_source"));
            Assert.AreEqual(1, await ScalarAsync<int>("SELECT attempts FROM sys_detail_fault"));
            Assert.Contains(state, await ScalarAsync<string>("SELECT last_error FROM sys_detail_fault"));
        }
        else
        {
            var error = await Assert.ThrowsExactlyAsync<KDbException>(WriteAsync);
            Assert.IsTrue(error.RolledBack);
            Assert.AreEqual("running", await ScalarAsync<string>("SELECT exec_status FROM data_source"));
            Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_detail_fault"));
        }
        Assert.AreEqual("2", await ScalarAsync<string>("SELECT extra->>'fail_count' FROM data_source"));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
        Assert.IsTrue(await ScalarAsync<bool>("SELECT NOT (extra ? 'added' OR extra ? 'updated') FROM sys_task"));
    }

    /// <summary>批首拒写不阻塞健康详情；同版本暂停后，输入变化立即解除旧隔离。</summary>
    [TestMethod]
    public async Task DetailRejectionYieldsAndPausesPerInput()
    {
        var task = await DispatchAsync("skip");
        await ExecuteAsync("""
            UPDATE sys_task SET task_detail=task_detail || '{"batch_limit":2}'::jsonb;
            ALTER TABLE data_detail ADD CONSTRAINT reject_first CHECK (source_id <> 1);
            """);
        var calls = new List<Uri>();
        using var handler = new ReleaseTests.ResponseHandler(request =>
        {
            var address = request.RequestUri!;
            var list = address == ReleaseList.Home;
            if (!list)
            {
                calls.Add(address);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(ReleaseTests.Fixture(list ? "list" : "detail")),
            };
        });
        using var client = new HttpClient(handler);
        using var gateway = new HttpGateway(client, TimeProvider.System);
        var engine = new RoundEngine(new ChannelBindings(_registry), gateway, _store);
        Assert.IsTrue(await _store.ClaimAsync(task, _ct));
        var error = await Assert.ThrowsExactlyAsync<DetailWriteException>(() => engine.RunAsync(task, _ct));
        Assert.AreEqual("本轮存在已隔离的详情写入故障", RoundEngine.Describe(error));
        Assert.AreEqual(2, calls.Distinct().Count());
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT source_id FROM data_detail"));
        Assert.AreEqual("1", await ScalarAsync<string>("SELECT extra->>'added' FROM sys_task"));
        var round = await _store.LoadAsync(task, _ct);
        var original = await ScalarAsync<byte[]>("SELECT raw FROM data_source WHERE id=1");
        var address = calls[0];
        var detail = ReleaseTests.Fixture("detail");
        var id = await ScalarAsync<long>("SELECT id FROM sys_detail_fault");
        await ExecuteAsync("UPDATE data_source SET extra=jsonb_build_object('fail_count',2) WHERE id=1");
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Assert.AreEqual(attempt, await ScalarAsync<int>("SELECT attempts FROM sys_detail_fault"));
            Assert.IsTrue(await ScalarAsync<bool>("SELECT last_error LIKE '%23514%' FROM sys_detail_fault"));
            Assert.AreEqual(id, await ScalarAsync<long>("SELECT id FROM sys_detail_fault"));
            if (attempt == 5)
            {
                Assert.IsTrue(await ScalarAsync<bool>("SELECT next_attempt_at IS NULL FROM sys_detail_fault"));
                break;
            }
            Assert.AreEqual(5 << (attempt - 1), await ScalarAsync<int>(
                "SELECT round(extract(epoch FROM next_attempt_at-update_time))::int FROM sys_detail_fault"));
            Assert.IsNull(await _store.TakeAsync(round, _ct));
            await ExecuteAsync("UPDATE sys_detail_fault SET next_attempt_at=now()-interval '1 second'");
            var retry = await _store.TakeAsync(round, _ct);
            Assert.IsNotNull(retry);
            Assert.IsFalse(await _store.SaveDetailAsync(task, retry, address, detail, _ct));
        }
        Assert.IsNull(await _store.TakeAsync(round, _ct));
        Assert.AreEqual("2", await ScalarAsync<string>("SELECT extra->>'fail_count' FROM data_source WHERE id=1"));
        CollectionAssert.AreEqual(original, await ScalarAsync<byte[]>("SELECT raw FROM data_source WHERE id=1"));
        await ExecuteAsync("UPDATE data_source SET write_mode='overwrite' WHERE id=1");
        var changed = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(changed);
        Assert.IsFalse(await _store.SaveDetailAsync(task, changed, address, detail, _ct));
        Assert.AreNotEqual(id, await ScalarAsync<long>("SELECT id FROM sys_detail_fault"));
        Assert.AreEqual(1, await ScalarAsync<int>("SELECT attempts FROM sys_detail_fault"));
        await ExecuteAsync("""
            ALTER TABLE data_detail DROP CONSTRAINT reject_first;
            UPDATE sys_detail_fault SET next_attempt_at=now()-interval '1 second';
            """);
        var recovered = await _store.TakeAsync(round, _ct);
        Assert.IsNotNull(recovered);
        Assert.IsTrue(await _store.SaveDetailAsync(task, recovered, address, detail, _ct));
        Assert.AreEqual(0L, await ScalarAsync<long>("SELECT count(*) FROM sys_detail_fault"));
        Assert.AreEqual(2L, await ScalarAsync<long>("SELECT count(*) FROM data_detail"));
    }
}
