using System.Data.Common;
using System.Globalization;
using System.Text;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>
///     sys_task 数据访问；状态迁移使用条件 UPDATE，extra 使用 JSONB 增量合并。
/// </summary>
/// <remarks>
///     SQL 中的状态集合从 <see cref="AdminTaskStatus" /> 枚举派生，与状态机共用同一事实源，
///     避免 WHERE 状态集合与状态机漂移（曾导致 running 任务无法重派/放弃，见 issue-tracker S）。
/// </remarks>
internal sealed class PostgresTaskRepository(IAdminDbConnectionFactory connectionFactory)
    : PostgresRepositoryBase(connectionFactory), ITaskRepository
{
    private const string TaskColumns =
        "id, node_id, task_type, task_detail::text AS task_detail, status, extra::text AS extra, create_time, update_time";

    // 状态集合由枚举派生：新增/调整状态时 SQL 与状态机自动保持一致，不再手写字面量。
    private static readonly string NonTerminalStatuses = string.Join(",",
        Enum.GetValues<AdminTaskStatus>()
            .Where(status => !status.IsTerminal())
            .Select(status => $"'{status.ToDbValue()}'"));

    private static readonly string TerminalStatuses = string.Join(",",
        Enum.GetValues<AdminTaskStatus>()
            .Where(status => status.IsTerminal())
            .Select(status => $"'{status.ToDbValue()}'"));


    public Task<SysTaskRecord> InsertAsync(SysTaskInsert insert, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO sys_task (node_id, task_type, task_detail, status, extra)
            SELECT @nodeId::uuid, @taskType::text, @taskDetail::jsonb, @status::text, @extra::jsonb
            WHERE @channelId::bigint IS NULL OR EXISTS (
                SELECT 1 FROM channel WHERE id=@channelId AND status='active'
                  AND (@expected::timestamptz IS NULL OR update_time=@expected::timestamptz) FOR SHARE
            )
            RETURNING id, node_id, task_type, task_detail::text AS task_detail, status, extra::text AS extra, create_time, update_time
            """;

        return ExecuteAsync(async db =>
        {
            var rows = await db.QueryToListAsync(
                ReadTask,
                sql,
                cancellationToken,
                Parameter("nodeId", insert.NodeId),
                Parameter("taskType", insert.TaskType),
                Parameter("taskDetail", insert.TaskDetailJson),
                Parameter("status", insert.Status),
                Parameter("extra", insert.ExtraJson),
                Parameter("channelId", insert.RequiredChannelId),
                // 跨驱动传递完整 UTC 微秒，避免默认 timestamp 绑定受会话时区或精度影响。
                Parameter("expected", insert.RequiredChannelUpdateTime?.ToString("O", CultureInfo.InvariantCulture)));

            return rows.Count > 0
                ? rows[0]
                : throw new ChannelUnavailableException();
        }, cancellationToken);
    }

    public Task<SysTaskRecord?> GetAsync(long id, CancellationToken cancellationToken)
    {
        var sql = $"SELECT {TaskColumns} FROM sys_task WHERE id=@id::bigint";
        return ExecuteAsync(async db =>
        {
            var rows = await db.QueryToListAsync(
                ReadTask,
                sql,
                cancellationToken,
                Parameter("id", id));
            return rows.Count > 0 ? rows[0] : null;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<SysTaskRecord>> FindNonTerminalAsync(CancellationToken cancellationToken)
    {
        var sql = $"SELECT {TaskColumns} FROM sys_task WHERE status IN ({NonTerminalStatuses}) ORDER BY id";
        return ExecuteAsync(
            async db => (IReadOnlyList<SysTaskRecord>)await db.QueryToListAsync(
                ReadTask,
                sql,
                cancellationToken),
            cancellationToken);
    }

    public Task<IReadOnlyList<SysTaskRecord>> FindNonTerminalByNodeAsync(
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT {TaskColumns}
            FROM sys_task
            WHERE status IN ({NonTerminalStatuses})
              AND node_id=@nodeId::uuid
            ORDER BY id
            """;

        return ExecuteAsync(
            async db => (IReadOnlyList<SysTaskRecord>)await db.QueryToListAsync(
                ReadTask,
                sql,
                cancellationToken,
                Parameter("nodeId", nodeId)),
            cancellationToken);
    }

    public Task<IReadOnlyList<SysTaskRecord>> FindStaleAsync(
        DateTime beforeUtc,
        int limit,
        CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT {TaskColumns}
            FROM sys_task
            WHERE status IN ({NonTerminalStatuses})
              AND update_time < @before::timestamptz
            ORDER BY update_time, id
            LIMIT @limit::int
            """;

        return ExecuteAsync(
            async db => (IReadOnlyList<SysTaskRecord>)await db.QueryToListAsync(
                ReadTask,
                sql,
                cancellationToken,
                Parameter("before", beforeUtc),
                Parameter("limit", limit)),
            cancellationToken);
    }

    public Task<IReadOnlyDictionary<long, DateTime>> GetLastRunTimesAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT (task_detail->>'channel_id')::bigint AS channel_id, max(create_time) AS last_run
            FROM sys_task
            WHERE jsonb_exists(task_detail, 'channel_id')
            GROUP BY 1
            """;

        return ExecuteAsync(async db =>
        {
            var rows = await db.QueryToListAsync(
                reader => new ChannelLastRun(reader.GetInt64(0), GetDateTime(reader, 1)),
                sql,
                cancellationToken);
            return (IReadOnlyDictionary<long, DateTime>)rows.ToDictionary(row => row.ChannelId, row => row.LastRun);
        }, cancellationToken);
    }

    public Task<bool> TryMarkPushedAsync(long id, string token, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE sys_task
            SET status='pushed',
                update_time=now(),
                extra = extra || jsonb_build_object('pushed_at', to_jsonb(now()))
            WHERE id=@id::bigint
              AND status='pushing'
              AND extra->>'dispatch_token' = @token::text
            """;

        return ExecuteAffectedAsync(sql, cancellationToken, Parameter("id", id), Parameter("token", token));
    }

    public Task<bool> TryMarkPushFailedAsync(
        long id,
        string token,
        string failure,
        CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE sys_task
            SET status='push_failed',
                update_time=now(),
                extra = extra || jsonb_build_object(
                    'push_failed_at', to_jsonb(now()),
                    'last_error', @error::text)
            WHERE id=@id::bigint
              AND status='pushing'
              AND extra->>'dispatch_token' = @token::text
            """;

        return ExecuteAffectedAsync(
            sql,
            cancellationToken,
            Parameter("id", id),
            Parameter("token", token),
            Parameter("error", failure));
    }

    public Task<bool> TryCancelAsync(long id, string reason, CancellationToken cancellationToken)
    {
        var sql = $"""
            UPDATE sys_task
            SET status='cancelled',
                update_time=now(),
                extra = extra || jsonb_build_object(
                    'cancelled_at', to_jsonb(now()),
                    'last_error', @reason::text)
            WHERE id=@id::bigint
              AND status NOT IN ({TerminalStatuses})
            """;

        return ExecuteAffectedAsync(
            sql,
            cancellationToken,
            Parameter("id", id),
            Parameter("reason", reason));
    }

    public Task<bool> TryRedispatchAsync(
        long id,
        Guid nodeId,
        string taskDetailJson,
        string token,
        CancellationToken cancellationToken)
    {
        // 重派覆盖全部非终态（含 running）：节点判死后 running 任务必须能重派，否则渠道互斥被永久占住。
        // “running 仅在探测确认不可达后重派”的约束由对账服务承担；token 轮换保证旧节点迟到写入被拒绝。
        var sql = $"""
            UPDATE sys_task
            SET node_id=@nodeId::uuid,
                status='pushing',
                update_time=now(),
                extra = (extra - 'dispatch_token' - 'last_error') ||
                        jsonb_build_object(
                            'dispatch_token', @token::text,
                            'fail_count', COALESCE((extra->>'fail_count')::int, 0) + 1,
                            'redispatched_at', to_jsonb(now()))
            WHERE id=@id::bigint
              AND task_detail=@taskDetail::jsonb
              AND status IN ({NonTerminalStatuses})
            """;

        return ExecuteAffectedAsync(
            sql,
            cancellationToken,
            Parameter("id", id),
            Parameter("nodeId", nodeId),
            Parameter("taskDetail", taskDetailJson),
            Parameter("token", token));
    }

    public Task<bool> TryAbandonAsync(long id, string reason, CancellationToken cancellationToken)
    {
        // 放弃同样覆盖全部非终态：running 任务达失败上限后必须能收敛到 abandoned，不能永久滞留。
        var sql = $"""
            UPDATE sys_task
            SET status='abandoned',
                update_time=now(),
                extra = extra || jsonb_build_object(
                    'abandoned_at', to_jsonb(now()),
                    'last_error', @reason::text)
            WHERE id=@id::bigint
              AND status IN ({NonTerminalStatuses})
            """;

        return ExecuteAffectedAsync(
            sql,
            cancellationToken,
            Parameter("id", id),
            Parameter("reason", reason));
    }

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
                Parameter("cutoff", cutoffUtc),
                Parameter("limit", batchSize)),
            cancellationToken);
    }

    public Task<PageResult<SysTaskRecord>> QueryAsync(TaskQuery query, CancellationToken cancellationToken)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var where = new StringBuilder("WHERE 1=1");
        var parameters = new List<DataParameter>();

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            where.Append(" AND status=@status::text");
            parameters.Add(Parameter("status", query.Status));
        }

        if (query.NodeId is { } nodeId)
        {
            where.Append(" AND node_id=@nodeId::uuid");
            parameters.Add(Parameter("nodeId", nodeId));
        }

        var countSql = $"SELECT count(*)::bigint FROM sys_task {where}";
        var listSql = $"""
            SELECT {TaskColumns}
            FROM sys_task
            {where}
            ORDER BY id DESC
            LIMIT @limit::int OFFSET @offset::int
            """;

        return ExecuteAsync(async db =>
        {
            var total = await db.ExecuteAsync<long>(
                countSql,
                cancellationToken,
                parameters.ToArray());

            var listParameters = new List<DataParameter>(parameters)
            {
                Parameter("limit", pageSize),
                Parameter("offset", (page - 1) * pageSize),
            };

            var items = await db.QueryToListAsync(
                ReadTask,
                listSql,
                cancellationToken,
                listParameters.ToArray());

            return new PageResult<SysTaskRecord>(items, page, pageSize, total);
        }, cancellationToken);
    }

    private Task<bool> ExecuteAffectedAsync(
        string sql,
        CancellationToken cancellationToken,
        params DataParameter[] parameters)
    {
        return ExecuteAsync(
            async db => await db.ExecuteAsync(sql, cancellationToken, parameters) > 0,
            cancellationToken);
    }

    private static SysTaskRecord ReadTask(DbDataReader reader)
    {
        return new SysTaskRecord(
            reader.GetInt64(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            GetDateTime(reader, 6),
            GetDateTime(reader, 7));
    }

    private sealed record ChannelLastRun(long ChannelId, DateTime LastRun);
}
