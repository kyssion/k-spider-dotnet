using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>三个入口遇到同样的回执与并发提交，只有人工重试需要向调用方解释每种冲突。</summary>
    public static IEnumerable<(string Entry, string Race, bool Sent, string Status, RetryOutcome? Retry)> DeliveryCases()
    {
        foreach (var entry in new[] { "create", "manual", "reconcile" })
        {
            yield return (entry, "none", true, "pushed", RetryOutcome.Dispatched);
            yield return (entry, "none", false, "push_failed", RetryOutcome.DispatchFailed);
            yield return (entry, "running", true, "running", RetryOutcome.Dispatched);
            yield return (entry, "running", false, "running", RetryOutcome.Conflict);
            yield return (entry, "abandon", true, "abandoned", RetryOutcome.Conflict);
            yield return (entry, "replace", true, "pushing", RetryOutcome.Conflict);
            yield return (entry, "replace", false, "pushing", RetryOutcome.Conflict);
            yield return (entry, "replace_running", true, "running", RetryOutcome.Conflict);
            yield return (entry, "disconnect", true, "pushing", null);
            yield return (entry, "disconnect", false, "pushing", null);
        }
    }

    /// <summary>使用真实条件更新和终态观察者。发送期间允许其他事务提交，迟到的回写不得重发或释放另一代的占用。</summary>
    [TestMethod]
    [DynamicData(nameof(DeliveryCases))]
    public Task DispatchRespectsOriginalAttempt(string entry, string race, bool sent, string status, RetryOutcome? retry)
    {
        var oldNode = Guid.NewGuid();
        var target = Guid.NewGuid();
        var nodes = new FakeNodeDirectory();
        nodes.Add(HistoryNode(target, "ready.example"));
        var dispatcher = new FakeNodeDispatcher { DispatchResult = sent };
        var observer = new RecordingTerminalObserver();
        return WithConsoleAsync(async (_, db, services, ct) =>
        {
            await SeedDeliveryAsync(db, oldNode, entry, ct);
            var tasks = services.GetRequiredService<IAdminTaskService>();
            var guard = services.GetRequiredService<ChannelRoundGuard>();
            var expectedToken = entry switch
            {
                "create" => CancellationToken.None,
                "manual" => services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping,
                _ => ct,
            };
            string? replacement = null;
            dispatcher.BeforeDispatchReturns = async (node, request, token) =>
            {
                Assert.AreEqual(expectedToken, token);
                Assert.AreEqual(target, node);
                Assert.AreEqual(1L, request.TaskId);
                Assert.AreNotEqual("old", request.DispatchToken.Value);
                Assert.IsTrue(guard.TryGetActiveTaskId(7, out var holder));
                Assert.AreEqual(1L, holder);
                replacement = await CommitBeforeReceiptAsync(tasks, db, request, race, ct);
            };

            Task DispatchAsync() => InvokeEntryAsync(services, entry, oldNode, retry, ct);

            if (race == "disconnect")
            {
                var error = await Assert.ThrowsExactlyAsync<KDbException>(DispatchAsync);
                Assert.IsTrue(error.IsUnavailable);
            }
            else
            {
                await DispatchAsync();
            }

            var packet = dispatcher.Dispatches.Single();
            await AssertReceiptAsync(tasks, packet, target, entry, status, replacement, ct);
            Assert.AreEqual(race != "abandon", guard.IsHeld(7));
            if (race == "abandon")
            {
                Assert.AreEqual((1L, 7L), observer.Notifications.Single());
                Assert.AreEqual(target, dispatcher.CancelNodes.Single());
                Assert.AreEqual(new CancelRequest(1, packet.DispatchToken), dispatcher.Cancels.Single());
            }
            else
            {
                Assert.IsEmpty(observer.Notifications);
                Assert.IsEmpty(dispatcher.Cancels);
            }
        }, services =>
        {
            services.AddSingleton<INodeDirectory>(nodes);
            services.AddSingleton<INodeDispatcher>(dispatcher);
            services.AddSingleton<ITaskTerminalObserver>(observer);
        });
    }

    /// <summary>建单返回轮次编号，重试返回操作结果，对账只观察持久化结果。</summary>
    private static async Task InvokeEntryAsync(IServiceProvider services, string entry, Guid oldNode, RetryOutcome? retry, CancellationToken ct)
    {
        switch (entry)
        {
            case "create":
                var created = await services.GetRequiredService<SchedulerLoop>().RunChannelAsync(7, ct);
                Assert.AreEqual(1L, created.TaskId, created.Error);
                break;
            case "manual":
                Assert.AreEqual(retry, await services.GetRequiredService<TaskRetryService>().RetryAsync(1, ct));
                break;
            case "reconcile":
                await services.GetRequiredService<IReconciliationService>().RequeueNodeTasksAsync(oldNode, ct);
                break;
            default:
                Assert.Fail($"未知派发入口 {entry}");
                break;
        }
    }

    /// <summary>同一节点也可承接新代任务，须分别核对状态、令牌和重派次数。</summary>
    private static async Task AssertReceiptAsync(IAdminTaskService tasks, DispatchRequest packet, Guid target,
        string entry, string status, string? replacement, CancellationToken ct)
    {
        var stored = await tasks.GetAsync(1, ct);
        Assert.IsNotNull(stored);
        Assert.AreEqual(status, stored.Status);
        Assert.AreEqual(target, stored.NodeId);
        var extra = TaskDetail.ReadDispatchIdentity(stored.ExtraJson);
        Assert.IsNotNull(extra);
        Assert.AreEqual(replacement ?? packet.DispatchToken.Value, extra.DispatchToken);
        var attempts = entry switch { "create" => 0, "manual" => 1, _ => 2 };
        Assert.AreEqual(attempts + (replacement is null ? 0 : 1), extra.FailCount);
        Assert.AreEqual(status switch
        {
            "abandoned" => "收尾放弃",
            "push_failed" when entry == "create" => "gRPC 下行写入失败",
            "push_failed" when entry == "manual" => "手动重试推送失败",
            "push_failed" => "重派下行写入失败",
            _ => null,
        }, extra.LastError);
    }

    /// <summary>建单走真实计划器。重试和对账从有一次失败的旧包开始，以便区分是否消耗重派次数。</summary>
    private static async Task SeedDeliveryAsync(NpgsqlConnection db, Guid oldNode, string entry, CancellationToken ct)
    {
        await using var sql = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('调度','delivery');
            INSERT INTO channel(id,category_id,channel_name,source_adapter,detail_adapter) OVERRIDING SYSTEM VALUE
                VALUES (7,1,'测试','stats.zxfb.list','stats.zxfb.detail')
            """, db);
        await sql.ExecuteNonQueryAsync(ct);
        if (entry != "create")
        {
            sql.CommandText = """
                INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
                VALUES (@node,'channel_round','{"channel_id":7,"round_type":"list","batch_limit":1}',
                    'run_failed','{"dispatch_token":"old","fail_count":1}')
                """;
            sql.Parameters.AddWithValue("node", oldNode);
            await sql.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>在已落库的 pushing 上制造竞争。断连仅针对本例写推送回执的连接。</summary>
    private static async Task<string?> CommitBeforeReceiptAsync(IAdminTaskService tasks, NpgsqlConnection db,
        DispatchRequest request, string race, CancellationToken ct)
    {
        var current = await tasks.GetAsync(request.TaskId, ct);
        Assert.IsNotNull(current);
        Assert.AreEqual("pushing", current.Status);
        Assert.AreEqual(request.DispatchToken.Value, TaskDetail.ReadDispatchIdentity(current.ExtraJson)?.DispatchToken);
        string? replacement = null;
        if (race is "replace" or "replace_running")
        {
            var next = await tasks.TryRedispatchAsync(current, current.NodeId, 3, ct);
            Assert.IsTrue(next.Applied);
            replacement = next.Token?.Value;
            Assert.IsNotNull(replacement);
            Assert.AreNotEqual(request.DispatchToken.Value, replacement);
        }
        if (race == "abandon")
        {
            Assert.IsTrue((await tasks.TryAbandonAsync(current, "收尾放弃", ct)).Applied);
        }
        if (race is "running" or "replace_running")
        {
            await using var take = new NpgsqlCommand("UPDATE sys_task SET status='running' WHERE status='pushing'", db);
            Assert.AreEqual(1, await take.ExecuteNonQueryAsync(ct));
        }
        if (race == "disconnect")
        {
            await using var disconnect = new NpgsqlCommand("""
                CREATE FUNCTION drop_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN PERFORM pg_terminate_backend(pg_backend_pid()); RETURN NEW; END $$;
                CREATE TRIGGER drop_receipt BEFORE UPDATE ON sys_task FOR EACH ROW
                    WHEN (NEW.status IN ('pushed','push_failed')) EXECUTE FUNCTION drop_receipt()
                """, db);
            await disconnect.ExecuteNonQueryAsync(ct);
        }
        return replacement;
    }
}
