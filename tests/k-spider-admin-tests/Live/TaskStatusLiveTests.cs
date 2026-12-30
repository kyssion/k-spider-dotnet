using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>用真实查询交叉检查渠道互斥、占槽、可重试、告警及清理。每个状态只放一条历史任务。</summary>
    [TestMethod]
    [DataRow("pushing", true, true, false, false)]
    [DataRow("pushed", true, true, false, false)]
    [DataRow("running", true, true, false, false)]
    [DataRow("push_failed", true, false, true, true)]
    [DataRow("run_failed", true, false, true, true)]
    [DataRow("success", false, false, false, false)]
    [DataRow("abandoned", false, false, false, true)]
    [DataRow("cancelled", false, false, false, false)]
    public Task TaskStatusScopesAgree(string status, bool inFlight, bool occupiesSlot, bool retryable, bool reported) =>
        WithConsoleAsync(async (_, db, services, ct) =>
        {
            var node = Guid.NewGuid();
            await using var seed = new NpgsqlCommand("""
                INSERT INTO channel_category(name,path) VALUES ('容量','slots');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter)
                VALUES (1,'原任务','s','d'),(1,'新任务','s','d');
                INSERT INTO sys_task(node_id,task_type,task_detail,status,extra,create_time,update_time)
                VALUES (@node,'channel_round','{"channel_id":1,"round_type":"list","batch_limit":1}',@status,
                    '{"dispatch_token":"first","fail_count":0}',now()-interval '2 minutes',now()-interval '2 minutes')
                """, db);
            seed.Parameters.AddWithValue("node", node);
            seed.Parameters.AddWithValue("status", status);
            await seed.ExecuteNonQueryAsync(ct);

            var tasks = services.GetRequiredService<ITaskRepository>();
            var task = await tasks.GetAsync(1, ct);
            Assert.IsNotNull(task);
            Assert.AreEqual(inFlight, (await tasks.FindNonTerminalByNodeAsync(node, ct)).Any());
            Assert.AreEqual(inFlight ? task.Id : (long?)null, (await tasks.RecoverRoundAsync(1, ct)).ActiveId);
            var metrics = await services.GetRequiredService<PostgresOperationsRepository>().ReadAsync(1, 24, 30, false, ct);
            var channel = metrics.Channels.Single(c => c.ChannelId == 1);
            Assert.AreEqual(inFlight ? task.Id : (long?)null, channel.InactiveTaskId);
            Assert.AreEqual(reported, channel.RepeatedFailure);
            var overview = await services.GetRequiredService<IOverviewRepository>().GetAsync(ct);
            Assert.AreEqual(reported, overview.RecentFailures.Any());
            Assert.AreEqual(retryable, TaskStateMachine.CanRetryManually(status));

            // 先用另一渠道探测原节点的唯一空位，失败任务在换代前就应该释放该空位。
            var next = new SysTaskInsert(node, "channel_round", """{"channel_id":2}""", "pushing", "{}", 2);
            if (occupiesSlot)
            {
                await Assert.ThrowsExactlyAsync<NodeFullException>(() => tasks.InsertAsync(next, ct));
            }
            else
            {
                Assert.AreEqual(node, (await tasks.InsertAsync(next, ct)).NodeId);
            }
            // 人工重试用另一空闲节点排除容量干扰。仍占槽的任务应允许同节点原地换代。
            Assert.AreEqual(retryable, await tasks.TryRedispatchAsync(task, Guid.NewGuid(), "manual", ct, manual: true));
            if (occupiesSlot)
            {
                Assert.IsTrue(await tasks.TryRedispatchAsync(task, node, "replace", ct));
                Assert.AreEqual(1, (await tasks.FindNonTerminalByNodeAsync(node, ct)).Count);
            }
            Assert.AreEqual(inFlight ? 0 : 1, await tasks.DeleteTerminalOlderThanAsync(metrics.Now, 10, ct));
        }, services => services.Configure<SchedulerOptions>(options => options.MaxInFlightPerNode = 1));
}
