using System.Globalization;
using KSpider.Admin.Common.Scheduling;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using LinqToDB.Data;
using Microsoft.Extensions.Options;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>
///     持有任务仓储的事务边界。建单同时推进渠道进度，回执丢失时按同一把渠道锁核对结果。
/// </summary>
/// <remarks>
///     SQL 中的状态集合从 <see cref="AdminTaskStatus" /> 枚举派生，与状态机共用同一事实源，
///     避免 WHERE 状态集合与状态机漂移（曾导致 running 任务无法重派/放弃，见 issue-tracker S）。
/// </remarks>
internal sealed partial class PostgresTaskRepository(IAdminDbConnectionFactory connectionFactory, IOptions<SchedulerOptions>? options = null,
    INodeDirectory? nodes = null)
    : PostgresRepositoryBase(connectionFactory), ITaskRepository
{
    private readonly TaskAssignmentLocks _locks = new((options?.Value ?? new SchedulerOptions()).MaxInFlightPerNode);

    // 旧包使用固定兜底。格式损坏的历史 JSON 不能使整页 SQL 的类型转换失败。
    private const string Deadline = """
        create_time + make_interval(secs=>CASE WHEN task_detail->>'max_runtime_seconds' ~ '^[1-9][0-9]{0,5}$'
            THEN (task_detail->>'max_runtime_seconds')::int ELSE 86400 END)
        """;

    // 状态集合由枚举派生：新增/调整状态时 SQL 与状态机自动保持一致，不再手写字面量。
    private static readonly string NonTerminalStatuses = string.Join(",",
        Enum.GetValues<AdminTaskStatus>()
            .Where(status => !status.IsTerminal())
            .Select(status => $"'{status.ToDbValue()}'"));

    private static readonly string TerminalStatuses = string.Join(",",
        Enum.GetValues<AdminTaskStatus>()
            .Where(status => status.IsTerminal())
            .Select(status => $"'{status.ToDbValue()}'"));

    /// <summary>先取得渠道排他行锁，再由下一条语句读取最新提交的任务与进度。锁等待前的快照不可用于建单。</summary>
    private static async Task CheckRoundAsync(DataConnection db, long channelId, SysTaskInsert insert, CancellationToken ct)
    {
        await db.ExecuteAsync("SET LOCAL lock_timeout='2s'", ct);
        var channel = await db.QueryToListAsync(r => (Schedule: r.GetString(0), Changed: GetDateTime(r, 1)), """
            SELECT schedule::text,update_time FROM channel
            WHERE id=@channel AND status='active' AND (@expected::timestamptz IS NULL OR update_time=@expected::timestamptz)
            FOR UPDATE
            """, ct, Parameter("channel", channelId),
            Parameter("expected", insert.RequiredChannelUpdateTime?.ToString("O", CultureInfo.InvariantCulture)));
        if (channel.Count == 0)
        {
            throw new ChannelUnavailableException();
        }

        // 短任务可能在竞争者获得锁前已经终结，非终态检查和到期判定缺一不可。
        var state = (await db.QueryToListAsync(r => (Active: r.GetBoolean(0), Now: GetDateTime(r, 1),
            Last: r.IsDBNull(2) ? (DateTime?)null : GetDateTime(r, 2)), $"""
            SELECT EXISTS (SELECT 1 FROM sys_task WHERE status IN ({NonTerminalStatuses})
                    AND task_detail->>'channel_id'=@channel::text),
                statement_timestamp(), (SELECT last_run_at FROM sys_channel_schedule WHERE channel_id=@channel)
            """, ct, Parameter("channel", channelId))).Single();
        if (state.Active || insert.Scheduled && !ScheduleRule.Parse(channel[0].Schedule).IsDue(
            state.Now, state.Last, channel[0].Changed))
        {
            throw new ChannelUnavailableException();
        }
    }

    /// <inheritdoc />
    public Task<SysTaskRecord> InsertAsync(SysTaskInsert insert, CancellationToken cancellationToken)
    {
        // 用锁后语句的数据库时间建单，排队等待不能提前消耗新任务的执行窗口。
        const string sql = $"""
            WITH created AS (
                INSERT INTO sys_task (node_id, task_type, task_detail, status, extra, create_time, update_time)
                VALUES (@nodeId::uuid, @taskType::text, @taskDetail::jsonb, @status::text, @extra::jsonb,
                    statement_timestamp(),statement_timestamp())
                RETURNING {TaskColumns}
            ), progress AS (
                INSERT INTO sys_channel_schedule(channel_id,last_run_at)
                SELECT @channelId::bigint,create_time FROM created WHERE @channelId::bigint IS NOT NULL
                ON CONFLICT(channel_id) DO UPDATE
                SET last_run_at=greatest(sys_channel_schedule.last_run_at,excluded.last_run_at)
            )
            SELECT * FROM created
            """;

        return ExecuteTaskTransactionAsync(async db =>
        {
            if (insert.RequiredChannelId is long id)
            {
                await CheckRoundAsync(db, id, insert, cancellationToken);
                await _locks.LockNodeAndRequireCapacityAsync(db, insert.NodeId, null, cancellationToken);
            }
            return (await db.QueryToListAsync(ReadTask, sql, cancellationToken,
                Parameter("nodeId", insert.NodeId), Parameter("taskType", insert.TaskType),
                Parameter("taskDetail", insert.TaskDetailJson), Parameter("status", insert.Status),
                Parameter("extra", insert.ExtraJson), Parameter("channelId", insert.RequiredChannelId))).Single();
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<(DateTime? LastRunAt, long? ActiveId)> RecoverRoundAsync(long channelId, CancellationToken ct) =>
        ExecuteTaskTransactionAsync(async db =>
        {
            // 建单持有渠道行锁。应答丢失时先与其互斥，再用下一条语句的新快照复核提交结果。
            await TaskAssignmentLocks.LockChannelAsync(db, channelId, ct);
            return (await db.QueryToListAsync(r => (
                LastRunAt: r.IsDBNull(0) ? (DateTime?)null : GetDateTime(r, 0),
                ActiveId: r.IsDBNull(1) ? (long?)null : r.GetInt64(1)), $"""
                SELECT (SELECT last_run_at FROM sys_channel_schedule WHERE channel_id=@channel),
                    (SELECT min(id) FROM sys_task WHERE status IN ({NonTerminalStatuses})
                      AND task_detail->>'channel_id'=@channel::text)
                """, ct, Parameter("channel", channelId))).Single();
        }, ct);

    /// <summary>建单、复核和迁移都依赖锁后语句取得新快照，显式使用读已提交隔离级别。</summary>
    private Task<T> ExecuteTaskTransactionAsync<T>(Func<DataConnection, Task<T>> action, CancellationToken ct) =>
        ExecuteAsync(db => InTransactionAsync(db, action, ct, System.Data.IsolationLevel.ReadCommitted), ct);

    /// <inheritdoc />
    public Task<int> DeleteTerminalOlderThanAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken cancellationToken)
    {
        var sql = $"""
            DELETE FROM sys_task
            WHERE id IN (
                SELECT id
                FROM sys_task
                WHERE status IN ({TerminalStatuses})
                  AND update_time < @cutoff::timestamptz
                ORDER BY update_time, id
                LIMIT @limit::int
            )
            """;

        return ExecuteAsync(
            db => db.ExecuteAsync(
                sql,
                cancellationToken,
                Parameter("cutoff", cutoffUtc.ToString("O", CultureInfo.InvariantCulture)),
                Parameter("limit", batchSize)),
            cancellationToken);
    }
}
