using System.Data;
using System.Data.Common;
using KSpider.Admin.Repository;
using KSpider.Admin.Repository.Postgres;
using LinqToDB;
using LinqToDB.Common;
using LinqToDB.Data;
using LinqToDB.Interceptors;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace KSpider.Admin.Tests.Live;

public sealed partial class ConsoleLiveTests
{
    /// <summary>直接在驱动执行前观察命令。真实 SQL 与映射照常执行，独立写连接可以在两次读取之间提交。</summary>
    private sealed class MetricsProbe(string connection, Func<int, CancellationToken, Task>? beforeRead = null)
        : CommandInterceptor, IAdminDbConnectionFactory
    {
        internal int Connections { get; private set; }
        internal int Commands { get; private set; }

        /// <summary>每次创建都计数，即使连接池稍后复用了同一条物理连接。</summary>
        public DataConnection Create()
        {
            Connections++;
            return new DataConnection(new DataOptions().UsePostgreSQL(connection).UseInterceptor(this));
        }

        /// <summary>计入所有命令，避免以后把标量查询放在渠道循环里却未被测试发现。</summary>
        public override DbCommand CommandInitialized(CommandEventData eventData, DbCommand command)
        {
            Commands++;
            return command;
        }

        /// <summary>在指定查询取得快照之前等待测试写入，保留驱动原有的读取流程。</summary>
        public override async Task<Option<DbDataReader>> ExecuteReaderAsync(CommandEventData eventData, DbCommand command,
            CommandBehavior commandBehavior, Option<DbDataReader> result, CancellationToken cancellationToken)
        {
            if (beforeRead is not null)
            {
                await beforeRead(Commands, cancellationToken);
            }
            return result;
        }
    }

    /// <summary>渠道从零增至 64 个，包含历史任务和损坏的旧报告。人工预览才可计入到期资源。</summary>
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(64)]
    public Task MetricsReadsStayBounded(int count) => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var seed = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('渠道','metrics');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,retention_days)
            SELECT 1,'渠道'||n,'s','d',1 FROM generate_series(1,@count) n;
            INSERT INTO data_source(channel_id,record_key,adapter,detail_adapter,raw,create_time)
            SELECT id,'来源','s','d','',now()-interval '2 days' FROM channel;
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra,create_time)
            SELECT gen_random_uuid(),'channel_round',jsonb_build_object('channel_id',c.id),'success',
                CASE WHEN n=63 THEN '{"discovered":"坏值","listed":7,"failed_page":-1,"list_complete":"true"}'::jsonb
                     ELSE '{}'::jsonb END,now()-make_interval(secs=>64-n)
            FROM channel c CROSS JOIN generate_series(1,64) n
            """, db);
        seed.Parameters.AddWithValue("count", count);
        await seed.ExecuteNonQueryAsync(ct);
        var connection = services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString;
        foreach (var preview in PreviewModes)
        {
            var probe = new MetricsProbe(connection);
            var metrics = await new PostgresOperationsRepository(probe).ReadAsync(3, 24, 60, preview, ct);
            Assert.AreEqual((1, 3), (probe.Connections, probe.Commands));
            Assert.AreEqual(count, metrics.Channels.Count);
            Assert.AreEqual(0L, metrics.Failed);
            Assert.IsNull(metrics.Incremental);
            foreach (var row in metrics.Channels)
            {
                Assert.AreEqual(preview ? 1L : 0L, row.ExpiredSources);
                Assert.AreEqual(1L, row.PendingDetails);
                Assert.IsNotNull(row.ReportTaskId);
                Assert.AreNotEqual(row.LatestTaskId, row.ReportTaskId);
                Assert.AreEqual((0L, 7L), (row.Discovered, row.Listed));
                Assert.IsNull(row.FailedPage);
                Assert.IsNull(row.ListComplete);
            }
        }
    });

    /// <summary>主汇总共用一个语句快照。后两条语句可见新提交，不能反过来改写最新轮次或报告。</summary>
    [TestMethod]
    public Task MetricsObserveCommitsBetweenStatements() => WithConsoleAsync(async (_, db, services, ct) =>
    {
        await using var writer = new NpgsqlCommand("""
            INSERT INTO channel_category(name,path) VALUES ('并发','concurrent');
            INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter) VALUES (1,'测试','s','d');
            INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
            VALUES (gen_random_uuid(),'channel_round','{"channel_id":1}','success','{"discovered":12}')
            """, db);
        await writer.ExecuteNonQueryAsync(ct);
        var connection = services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString;
        var probe = new MetricsProbe(connection, async (index, token) =>
        {
            // 任务缺少执行参数和派发令牌，但仍可识别渠道。异常和冲突必须来自同一批记录。
            writer.CommandText = index switch
            {
                2 => """
                    INSERT INTO sys_task(node_id,task_type,task_detail,status,extra)
                    SELECT gen_random_uuid(),'channel_round','{"channel_id":1}','run_failed','{"discovered":3}'
                    FROM generate_series(1,2)
                    """,
                3 => """
                    UPDATE sys_task SET status='cancelled' WHERE id>1;
                    INSERT INTO sys_host_cooldown(host,cooldown_until,last_error)
                    VALUES ('example.invalid',now()+interval '1 hour','等待')
                    """,
                _ => "",
            };
            if (writer.CommandText.Length > 0)
            {
                await writer.ExecuteNonQueryAsync(token);
            }
        });

        var metrics = await new PostgresOperationsRepository(probe).ReadAsync(1, 24, 60, false, ct);
        Assert.AreEqual((1, 3), (probe.Connections, probe.Commands));
        var channel = metrics.Channels.Single();
        Assert.AreEqual(1L, channel.LatestTaskId);
        Assert.AreEqual(1L, channel.ReportTaskId);
        Assert.AreEqual(12L, channel.Discovered);
        Assert.IsFalse(channel.RepeatedFailure);
        CollectionAssert.AreEqual(new long[] { 2, 3 }, metrics.InvalidTasks.ToArray());
        var conflict = metrics.Conflicts.Single();
        Assert.AreEqual(1L, conflict.Channel);
        CollectionAssert.AreEqual(new long[] { 2, 3 }, conflict.Ids);
        Assert.AreEqual("example.invalid", metrics.HostWaits.Single().Host);
    });
}
