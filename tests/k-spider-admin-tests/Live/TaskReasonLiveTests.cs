using System.Net;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>合法的取消原因不应因截断或数据库文本限制阻止取消。复读持久化内容，重试不覆盖原原因或重复通知。</summary>
    [TestMethod]
    [DataRow(1999, "🌐尾", "")]
    [DataRow(1998, "🌐尾", "🌐")]
    [DataRow(1999, "字尾", "字")]
    [DataRow(0, "人工\0取消", "人工\uFFFD取消")]
    public Task CancellationKeepsWritableReason(int length, string suffix, string kept)
    {
        var dispatcher = new FakeNodeDispatcher();
        return WithConsoleAsync(async (client, db, services, ct) =>
        {
            var guard = services.GetRequiredService<ChannelRoundGuard>();
            await SeedReasonTaskAsync(db, "running", ct);
            Assert.IsTrue(guard.TryAcquire(7, 1));

            // ASCII 前缀使测试只触发服务的字符边界，避免先撞到 HTTP 请求行字节上限。
            var prefix = new string('a', length);
            const string path = "/api/tasks/1/cancel";
            using var response = await client.PostAsync(path + "?reason=" + Uri.EscapeDataString(prefix + suffix), null, ct);
            Assert.AreEqual(HttpStatusCode.NoContent, response.StatusCode);
            Assert.IsFalse(guard.IsHeld(7));
            using var again = await client.PostAsync(path, null, ct);
            Assert.AreEqual(HttpStatusCode.NoContent, again.StatusCode);
            Assert.AreEqual("original", dispatcher.Cancels.Single().DispatchToken.Value);
            Assert.AreEqual(prefix + kept, await StoredReasonAsync(db, "cancelled", ct));
        }, services => services.AddSingleton<INodeDispatcher>(dispatcher));
    }

    /// <summary>下行失败与放弃也写入同一字段。前一次诊断不能阻断状态迁移，下一次应覆盖旧原因。</summary>
    [TestMethod]
    public Task PushFailureAndAbandonmentKeepWritableReasons() =>
        WithConsoleAsync(async (_, db, services, ct) =>
        {
            await SeedReasonTaskAsync(db, "pushing", ct);
            var tasks = services.GetRequiredService<IAdminTaskService>();
            var token = DispatchToken.From("original");
            var prefix = new string('文', 1999);
            Assert.IsTrue((await tasks.MarkPushFailedAsync(1, token, prefix + "🌐", ct)).Applied);
            Assert.AreEqual(prefix, await StoredReasonAsync(db, "push_failed", ct));

            var failed = await tasks.GetAsync(1, ct);
            Assert.IsNotNull(failed);
            Assert.IsTrue((await tasks.TryAbandonAsync(failed, "停止\0重试", ct)).Applied);
            Assert.AreEqual("停止\uFFFD重试", await StoredReasonAsync(db, "abandoned", ct));
        });

    private static async Task SeedReasonTaskAsync(NpgsqlConnection db, string status, CancellationToken ct)
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES(gen_random_uuid(),'channel_round','{"channel_id":7,"round_type":"list","batch_limit":10}',
                   @status,'{"dispatch_token":"original","fail_count":0}')
            """, db);
        sql.Parameters.AddWithValue("status", status);
        await sql.ExecuteNonQueryAsync(ct);
    }

    private static async Task<string?> StoredReasonAsync(NpgsqlConnection db, string status, CancellationToken ct)
    {
        await using var sql = new NpgsqlCommand("SELECT extra->>'last_error' FROM sys_task WHERE id=1 AND status=@status", db);
        sql.Parameters.AddWithValue("status", status);
        return (string?)await sql.ExecuteScalarAsync(ct);
    }
}
