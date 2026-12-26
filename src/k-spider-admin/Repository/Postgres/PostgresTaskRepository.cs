using System.Data.Common;
using System.Globalization;
using System.Text;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Grpc.Execution;
using LinqToDB;
using LinqToDB.Data;
using Microsoft.Extensions.Options;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>
///     sys_task 数据访问；状态迁移使用条件 UPDATE，extra 使用 JSONB 增量合并。
/// </summary>
/// <remarks>
///     SQL 中的状态集合从 <see cref="AdminTaskStatus" /> 枚举派生，与状态机共用同一事实源，
///     避免 WHERE 状态集合与状态机漂移（曾导致 running 任务无法重派/放弃，见 issue-tracker S）。
/// </remarks>
internal sealed class PostgresTaskRepository(IAdminDbConnectionFactory connectionFactory, IOptions<SchedulerOptions>? options = null,
    INodeDirectory? nodes = null)
    : PostgresRepositoryBase(connectionFactory), ITaskRepository
{
    private readonly int _capacity = (options?.Value ?? new SchedulerOptions()).MaxInFlightPerNode;

    /// <summary>先锁渠道再按目标节点串行化，锁后的新快照包含先前提交，心跳滞后也不会超派。</summary>
    private async Task<bool> HasCapacityAsync(DataConnection db, Guid target, long? replacing, CancellationToken ct)
    {
        await db.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@target::text,3737))", ct,
            Parameter("target", target));
        return await db.ExecuteAsync<bool>("""
            SELECT count(*) < @capacity FROM sys_task
            WHERE node_id=@target AND status IN ('pushing','pushed','running')
              AND (@replacing::bigint IS NULL OR id<>@replacing)
            """, ct, Parameter("target", target), Parameter("capacity", _capacity), Parameter("replacing", replacing));
    }

    // 旧包使用固定兜底。格式损坏的历史 JSON 不能使整页 SQL 的类型转换失败。
    private const string Deadline = """
        create_time + make_interval(secs=>CASE WHEN task_detail->>'max_runtime_seconds' ~ '^[1-9][0-9]{0,5}$'
            THEN (task_detail->>'max_runtime_seconds')::int ELSE 86400 END)
        """;

    private const string TaskColumns =
        "id, node_id, task_type, task_detail::text AS task_detail, status, extra::text AS extra, create_time, update_time";

    // 兼容旧任务和不完整的 JSON，不将任意渠道文本强转为数字。
    private const string ReconciliationColumns = TaskColumns + """
        ,(SELECT c.status FROM channel c WHERE c.id::text=sys_task.task_detail->>'channel_id')
        """;

    // 状态集合由枚举派生：新增/调整状态时 SQL 与状态机自动保持一致，不再手写字面量。
    private static readonly string NonTerminalStatuses = string.Join(",",
        Enum.GetValues<AdminTaskStatus>()
            .Where(status => !status.IsTerminal())
            .Select(status => $"'{status.ToDbValue()}'"));

    private static readonly string ManualRetryStatuses = string.Join(",",
        Enum.GetValues<AdminTaskStatus>()
            .Select(status => status.ToDbValue())
            .Where(TaskStateMachine.CanRetryManually)
            .Select(status => $"'{status}'"));

    private static readonly string TerminalStatuses = string.Join(",",
        Enum.GetValues<AdminTaskStatus>()
            .Where(status => status.IsTerminal())
            .Select(status => $"'{status.ToDbValue()}'"));


    /// <inheritdoc />
    public Task<DateTime> GetDatabaseUtcNowAsync(CancellationToken cancellationToken)
    {
        // 读取 timestamptz 本身，不依赖连接时区，也不在宿主机和数据库之间缓存偏移。
        return ExecuteAsync(async db => await db.ExecuteAsync<DateTime>(
            "SELECT statement_timestamp()", cancellationToken), cancellationToken);
    }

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
        if (state.Active || insert.Scheduled && !Due.IsDue(ChannelSchedule.Parse(channel[0].Schedule),
            state.Now, state.Last, channel[0].Changed))
        {
            throw new ChannelUnavailableException();
        }
    }

    private static readonly ChannelScheduleEvaluator Due = new();

    public Task<SysTaskRecord> InsertAsync(SysTaskInsert insert, CancellationToken cancellationToken)
    {
        // 用锁后语句的数据库时间建单，排队等待不能提前消耗新任务的执行窗口。
        const string sql = """
            WITH created AS (
                INSERT INTO sys_task (node_id, task_type, task_detail, status, extra, create_time, update_time)
                VALUES (@nodeId::uuid, @taskType::text, @taskDetail::jsonb, @status::text, @extra::jsonb,
                    statement_timestamp(),statement_timestamp())
                RETURNING id, node_id, task_type, task_detail::text AS task_detail, status, extra::text AS extra, create_time, update_time
            ), progress AS (
                INSERT INTO sys_channel_schedule(channel_id,last_run_at)
                SELECT @channelId::bigint,create_time FROM created WHERE @channelId::bigint IS NOT NULL
                ON CONFLICT(channel_id) DO UPDATE
                SET last_run_at=greatest(sys_channel_schedule.last_run_at,excluded.last_run_at)
            )
            SELECT * FROM created
            """;

        return ExecuteAsync(async db =>
        {
            await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
            try
            {
                if (insert.RequiredChannelId is long id)
                {
                    await CheckRoundAsync(db, id, insert, cancellationToken);
                    if (!await HasCapacityAsync(db, insert.NodeId, null, cancellationToken))
                    {
                        throw new NodeFullException();
                    }
                }
                var task = (await db.QueryToListAsync(ReadTask, sql, cancellationToken,
                    Parameter("nodeId", insert.NodeId), Parameter("taskType", insert.TaskType),
                    Parameter("taskDetail", insert.TaskDetailJson), Parameter("status", insert.Status),
                    Parameter("extra", insert.ExtraJson), Parameter("channelId", insert.RequiredChannelId))).Single();
                await transaction.CommitAsync(cancellationToken);
                return task;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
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

    /// <inheritdoc />
    public Task<(DateTime? LastRunAt, long? ActiveId)> RecoverRoundAsync(long channelId, CancellationToken ct) =>
        ExecuteAsync(async db =>
        {
            await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
            try
            {
                // 建单持有渠道行锁。应答丢失时先与其互斥，再用下一条语句的新快照复核提交结果。
                await db.ExecuteAsync("SET LOCAL lock_timeout='2s'", ct);
                await db.ExecuteAsync("SELECT id FROM channel WHERE id=@channel FOR UPDATE", ct, Parameter("channel", channelId));
                var state = (await db.QueryToListAsync(r => (
                    LastRunAt: r.IsDBNull(0) ? (DateTime?)null : GetDateTime(r, 0),
                    ActiveId: r.IsDBNull(1) ? (long?)null : r.GetInt64(1)), $"""
                    SELECT (SELECT last_run_at FROM sys_channel_schedule WHERE channel_id=@channel),
                        (SELECT min(id) FROM sys_task WHERE status IN ({NonTerminalStatuses})
                          AND task_detail->>'channel_id'=@channel::text)
                    """, ct, Parameter("channel", channelId))).Single();
                await transaction.CommitAsync(ct);
                return state;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }, ct);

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
            SELECT {ReconciliationColumns}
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
        CancellationToken cancellationToken,
        (DateTime UpdatedAt, long Id)? after = null, DateTime? observedAt = null)
    {
        var sql = $"""
            SELECT {ReconciliationColumns}
            FROM sys_task
            WHERE status IN ({NonTerminalStatuses})
              AND (update_time < @before::timestamptz OR
                {Deadline} <= @observedAt::timestamptz)
              AND (@updated::timestamptz IS NULL OR (update_time, id) > (@updated::timestamptz, @lastId::bigint))
            ORDER BY update_time, id
            LIMIT @limit::int
            """;

        return ExecuteAsync(
            async db => (IReadOnlyList<SysTaskRecord>)await db.QueryToListAsync(
                ReadTask,
                sql,
                cancellationToken,
                Parameter("observedAt", observedAt?.ToString("O", CultureInfo.InvariantCulture)),
                Parameter("updated", after?.UpdatedAt.ToString("O", CultureInfo.InvariantCulture)),
                Parameter("lastId", after?.Id),
                Parameter("before", beforeUtc.ToString("O", CultureInfo.InvariantCulture)),
                Parameter("limit", limit)),
            cancellationToken);
    }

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

    // 自动对账和人工操作按同一代竞争。扫描中途节点上报进度也必须重新评估，不能误杀活任务。
    private const string SameAttempt = """
        id=@id::bigint AND node_id=@observedNode::uuid AND task_type=@observedType AND create_time=@observedCreated::timestamptz
        AND status=@observedStatus::text AND task_detail=@observedDetail::jsonb
        AND update_time=@observedTime::timestamptz
        AND (extra->>'dispatch_token') IS NOT DISTINCT FROM (@observedExtra::jsonb->>'dispatch_token')
        """;

    private static DataParameter[] Observed(SysTaskRecord task) =>
    [
        Parameter("id", task.Id), Parameter("observedStatus", task.Status),
        Parameter("observedNode", task.NodeId), Parameter("observedType", task.TaskType),
        Parameter("observedCreated", task.CreateTime.ToString("O", CultureInfo.InvariantCulture)),
        Parameter("observedDetail", task.TaskDetailJson), Parameter("observedExtra", task.ExtraJson),
        Parameter("observedTime", task.UpdateTime.ToString("O", CultureInfo.InvariantCulture)),
    ];

    /// <summary>只在列表被阻断时检查异域回填。覆盖和追加依赖本轮列表成功，不得借历史待办提前换代。</summary>
    private static readonly string RetryDuringHostWait = $"""
        AND CASE WHEN EXISTS (
            SELECT FROM sys_host_cooldown WHERE host=@listHost
              -- 过期不代表请求已结束。短时占用仍由网关等待，未确认释放时只允许有实际产出的异域回填。
              AND (cooldown_until>statement_timestamp()
                   OR (lease_token IS NOT NULL AND lease_until<=statement_timestamp()))
        ) THEN @canBackfill AND EXISTS (
            SELECT FROM data_source s
            CROSS JOIN LATERAL (SELECT {DetailInputs.TargetHost} AS host) h
            WHERE s.channel_id=@channel AND s.exec_status<>'success' AND h.host<>@listHost
              AND h.host=ANY(@hosts::text[]) AND s.adapter=ANY(@codes::text[]) AND s.detail_adapter=ANY(@codes::text[])
              AND (NOT (s.extra ? 'wait_host') OR s.extra->>'wait_host'='' OR s.extra->>'wait_host'=ANY(@hosts::text[]))
              AND {DetailInputs.Eligible("statement_timestamp()")}
              AND NOT EXISTS (SELECT FROM sys_host_cooldown c WHERE c.host=h.host
                  AND (c.lease_token IS NOT NULL OR c.cooldown_until>statement_timestamp()))
        ) ELSE true END
        """;

    public Task<bool> TryRedispatchAsync(
        SysTaskRecord expected,
        Guid nodeId,
        string token,
        CancellationToken cancellationToken,
        bool manual = false)
    {
        // 旧任务的轮次窗口、配置和业务重试信息都不能因手动点击而改变。
        var channelId = TaskDetail.ChannelOf(expected.TaskDetailJson);
        if (channelId <= 0)
        {
            return Task.FromResult(false);
        }
        // 任务快照不可变，换源后不能按新渠道的域名决定旧任务是否重派。旧包没有可靠域名时沿用原判据。
        var execution = !manual && expected.Status == AdminTaskStatus.RunFailed.ToDbValue()
            ? TaskDetail.ReadForDispatch(expected.TaskDetailJson)?.Execution : null;
        var listHost = execution?.Crawl?.Page(1).Host ??
            (execution?.SourceAdapter == "stats.zxfb.list" ? ChannelExecution.StatsHost : null);
        var eligible = manual ? $"""
            status IN ({ManualRetryStatuses}) AND task_type='channel_round'
            AND task_detail->>'round_type'='list'
            AND EXISTS (SELECT 1 FROM channel c WHERE c.id=@channel AND c.status='active')
            """ : $"""
            status IN ({NonTerminalStatuses})
            AND NOT EXISTS (SELECT 1 FROM channel c WHERE c.id=@channel AND c.status<>'active')
            """;
        var parameters = new List<DataParameter>(Observed(expected))
        {
            Parameter("nodeId", nodeId), Parameter("token", token), Parameter("manual", manual), Parameter("channel", channelId),
        };
        if (listHost is not null)
        {
            // 等待期间没有明确上报能力的节点不能接手历史回填。最终请求许可仍由 crawler 领取。
            var target = execution?.WriteMode == "skip" && nodes?.TryGet(nodeId, out var node) == true && node.CanExecute(execution)
                ? node : null;
            eligible += "\n" + RetryDuringHostWait;
            parameters.Add(Parameter("listHost", listHost));
            parameters.Add(Parameter("canBackfill", target is not null));
            parameters.Add(Parameter("hosts", target?.AllowedHosts?.Select(h => h.ToLowerInvariant()).ToArray() ?? Array.Empty<string>()));
            parameters.Add(Parameter("codes", target?.AdapterCodes?.ToArray() ?? Array.Empty<string>()));
        }
        var sql = $"""
            UPDATE sys_task
            SET node_id=@nodeId::uuid,
                status='pushing',
                update_time=now(),
                extra = (extra - 'dispatch_token' - 'last_error') ||
                        jsonb_build_object('dispatch_token', @token::text, 'redispatched_at', to_jsonb(now())) ||
                        CASE WHEN @manual::boolean THEN jsonb_build_object()
                             ELSE jsonb_build_object('fail_count', COALESCE((extra->>'fail_count')::int, 0) + 1) END
            WHERE {SameAttempt} AND {eligible} AND {Deadline}>clock_timestamp()
                AND task_detail->>'channel_id'=@channel::text
                AND NOT EXISTS (
                    SELECT 1 FROM sys_task other WHERE other.id<>sys_task.id
                      AND other.status IN ({NonTerminalStatuses})
                      AND other.task_detail->>'channel_id'=@channel::text)
            """;

        return ApplyUnderChannelLockAsync(channelId, sql, (nodeId, expected.Id), cancellationToken, parameters.ToArray());
    }

    // 建单、重派和放弃按同一渠道锁排序。锁后独立语句读取新快照，不能提前轮换代次或递增次数。
    private Task<bool> ApplyUnderChannelLockAsync(long channelId, string sql, (Guid Node, long TaskId)? assignment,
        CancellationToken cancellationToken,
        params DataParameter[] parameters) => ExecuteAsync(async db =>
        {
            await using var transaction = await db.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
            try
            {
                await db.ExecuteAsync("SET LOCAL lock_timeout='2s'", cancellationToken);
                await db.ExecuteAsync("SELECT id FROM channel WHERE id=@channel FOR UPDATE", cancellationToken,
                    Parameter("channel", channelId));
                if (assignment is { } target && !await HasCapacityAsync(db, target.Node, target.TaskId, cancellationToken))
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return false;
                }
                var changed = await db.ExecuteAsync(sql, cancellationToken, parameters);
                await transaction.CommitAsync(cancellationToken);
                return changed == 1;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }, cancellationToken);

    public Task<bool> TryAbandonAsync(SysTaskRecord expected, string reason, CancellationToken cancellationToken)
    {
        // 已达到自动重派上限的任务仍可能刚刚被手动重试，放弃动作不能跨越派发代次。
        var sql = $"""
            UPDATE sys_task
            SET status='abandoned',
                update_time=now(),
                extra = extra || jsonb_build_object(
                    'abandoned_at', to_jsonb(now()),
                    'last_error', @reason::text)
            WHERE {SameAttempt} AND status IN ({NonTerminalStatuses})
              AND ({Deadline}<=clock_timestamp() OR NOT EXISTS (
                  SELECT 1 FROM channel c WHERE c.id=@channel AND c.status<>'active'
                    AND NOT (c.status='retired' AND @retired)))
            """;

        var channelId = TaskDetail.ChannelOf(expected.TaskDetailJson);
        return ApplyUnderChannelLockAsync(channelId, sql, null, cancellationToken, [.. Observed(expected),
            Parameter("channel", channelId), Parameter("retired", expected.ChannelStatus == "retired"), Parameter("reason", reason)]);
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
                Parameter("cutoff", cutoffUtc.ToString("O", CultureInfo.InvariantCulture)),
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
            GetDateTime(reader, 7))
        {
            ChannelStatus = reader.FieldCount > 8 ? GetNullableString(reader, 8) : null,
        };
    }

    private sealed record ChannelLastRun(string? ChannelId, DateTime LastRun);
}
