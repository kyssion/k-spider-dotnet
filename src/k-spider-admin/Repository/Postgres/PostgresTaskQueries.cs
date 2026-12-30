using System.Data.Common;
using System.Globalization;
using System.Text;
using KSpider.Admin.Repository.Models;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>只读任务查询。对账额外读取渠道状态，普通单条查询保留原任务快照。</summary>
internal sealed partial class PostgresTaskRepository
{
    private const string TaskColumns =
        "id, node_id, task_type, task_detail::text AS task_detail, status, extra::text AS extra, create_time, update_time";

    // 兼容旧任务和不完整的 JSON，不将任意渠道文本强转为数字。
    private const string ReconciliationColumns = TaskColumns + """
        ,(SELECT c.status FROM channel c WHERE c.id::text=sys_task.task_detail->>'channel_id')
        """;

    /// <inheritdoc />
    public Task<DateTime> GetDatabaseUtcNowAsync(CancellationToken cancellationToken)
    {
        // 读取 timestamptz 本身，不依赖连接时区，也不在宿主机和数据库之间缓存偏移。
        return ExecuteAsync(db => db.ExecuteAsync<DateTime>(
            "SELECT statement_timestamp()", cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public Task<IReadOnlyList<SysTaskRecord>> FindNonTerminalAsync(CancellationToken cancellationToken)
    {
        var sql = $"SELECT {TaskColumns} FROM sys_task WHERE status IN ({TaskStatusSql.NonTerminal}) ORDER BY id";
        return ExecuteAsync(
            async db => (IReadOnlyList<SysTaskRecord>)await db.QueryToListAsync(
                ReadTask,
                sql,
                cancellationToken),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SysTaskRecord>> FindNonTerminalByNodeAsync(
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT {ReconciliationColumns}
            FROM sys_task
            WHERE status IN ({TaskStatusSql.NonTerminal})
              AND node_id=@nodeId::uuid
            ORDER BY id
            """;

        return ExecuteAsync(
            async db => (IReadOnlyList<SysTaskRecord>)await db.QueryToListAsync(
                ReadReconciliationTask,
                sql,
                cancellationToken,
                Parameter("nodeId", nodeId)),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SysTaskRecord>> FindStaleAsync(
        DateTime beforeUtc,
        int limit,
        CancellationToken cancellationToken,
        (DateTime UpdatedAt, long Id)? after = null, DateTime? observedAt = null)
    {
        var sql = $"""
            SELECT {ReconciliationColumns}
            FROM sys_task
            WHERE status IN ({TaskStatusSql.NonTerminal})
              AND (update_time < @before::timestamptz OR
                {Deadline} <= @observedAt::timestamptz)
              AND (@updated::timestamptz IS NULL OR (update_time, id) > (@updated::timestamptz, @lastId::bigint))
            ORDER BY update_time, id
            LIMIT @limit::int
            """;

        return ExecuteAsync(
            async db => (IReadOnlyList<SysTaskRecord>)await db.QueryToListAsync(
                ReadReconciliationTask,
                sql,
                cancellationToken,
                Parameter("observedAt", observedAt?.ToString("O", CultureInfo.InvariantCulture)),
                Parameter("updated", after?.UpdatedAt.ToString("O", CultureInfo.InvariantCulture)),
                Parameter("lastId", after?.Id),
                Parameter("before", beforeUtc.ToString("O", CultureInfo.InvariantCulture)),
                Parameter("limit", limit)),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyDictionary<long, DateTime>> GetLastRunTimesAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT task_detail->>'channel_id' AS channel_id, max(create_time) AS last_run
            FROM sys_task
            WHERE jsonb_exists(task_detail, 'channel_id')
            GROUP BY 1
            UNION ALL
            SELECT channel_id::text,last_run_at FROM sys_channel_schedule
            """;

        return ExecuteAsync(async db =>
        {
            var rows = await db.QueryToListAsync(
                reader => new ChannelLastRun(GetNullableString(reader, 0), GetDateTime(reader, 1)),
                sql,
                cancellationToken);
            // 历史 JSONB 的单个脏值不能使整批聚合转换失败。不同文本也可能对应同一数字主键。
            var latest = new Dictionary<long, DateTime>();
            foreach (var row in rows)
            {
                if (long.TryParse(row.ChannelId, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    && id > 0 && (!latest.TryGetValue(id, out var previous) || previous < row.LastRun))
                {
                    latest[id] = row.LastRun;
                }
            }
            return (IReadOnlyDictionary<long, DateTime>)latest;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PageResult<SysTaskRecord>> QueryAsync(TaskQuery query, CancellationToken cancellationToken)
    {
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

        return QueryPageAsync(new PageWindow(query.Page, query.PageSize), TaskColumns,
            $"sys_task {where}", "id DESC",
            ReadTask, parameters, cancellationToken);
    }

    // 对账与分页都在基础列后追加一列，不能用字段数把分页总数认作渠道状态。
    private static SysTaskRecord ReadReconciliationTask(DbDataReader reader) => MapTask(reader, GetNullableString(reader, 8));

    private static SysTaskRecord ReadTask(DbDataReader reader) => MapTask(reader, null);

    private static SysTaskRecord MapTask(DbDataReader reader, string? channelStatus)
    {
        return new SysTaskRecord(
            reader.GetInt64(0),
            reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            GetDateTime(reader, 6),
            GetDateTime(reader, 7))
        {
            ChannelStatus = channelStatus,
        };
    }

    private sealed record ChannelLastRun(string? ChannelId, DateTime LastRun);
}
