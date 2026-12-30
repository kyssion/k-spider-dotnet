using System.Globalization;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using KSpider.Grpc.Execution;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>既有任务的条件迁移。推送回执按令牌核对，重派与放弃还需锁后核对原始代次和进度。</summary>
internal sealed partial class PostgresTaskRepository
{
    private static readonly string ManualRetryStatuses = string.Join(",",
        Enum.GetValues<AdminTaskStatus>()
            .Select(status => status.ToDbValue())
            .Where(TaskStateMachine.CanRetryManually)
            .Select(status => $"'{status}'"));

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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
    private async Task<bool> ApplyUnderChannelLockAsync(long channelId, string sql, (Guid Node, long TaskId)? assignment,
        CancellationToken cancellationToken, params DataParameter[] parameters)
    {
        try
        {
            return await ExecuteTaskTransactionAsync(async db =>
            {
                await TaskAssignmentLocks.LockChannelAsync(db, channelId, cancellationToken);
                if (assignment is { } target)
                {
                    await _locks.LockNodeAndRequireCapacityAsync(db, target.Node, target.TaskId, cancellationToken);
                }
                return await db.ExecuteAsync(sql, cancellationToken, parameters) == 1;
            }, cancellationToken);
        }
        catch (NodeFullException)
        {
            // 与建单共用满载回滚路径，条件迁移仍以 false 表示未取得目标节点。
            return false;
        }
    }

    /// <inheritdoc />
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

    private Task<bool> ExecuteAffectedAsync(
        string sql,
        CancellationToken cancellationToken,
        params DataParameter[] parameters)
    {
        return ExecuteAsync(
            async db => await db.ExecuteAsync(sql, cancellationToken, parameters) > 0,
            cancellationToken);
    }
}
