using System.Text.Json;
using KSpider.Grpc.Execution;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Channel;
using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Crawler.Repository;

/// <summary>状态、归属或派发代次已变化，旧执行上下文立即退出，不再尝试写终态。</summary>
internal sealed class DispatchLostException : Exception;

/// <summary>接单和每一批业务写入都以库内任务为准，任何事务都不跨 HTTP 请求。</summary>
internal sealed partial class RoundRepository(string connectionString)
{
    private readonly DataOptions _options = new DataOptions().UsePostgreSQL(connectionString);
    // 排队和重派不延长原始截止时间。即使 admin 暂时离线，过期快照也不能接单或提交新批次。
    private const string Owner = """
        id=@id AND node_id=@node AND extra->>'dispatch_token'=@token
        AND (task_detail->>'max_runtime_seconds' IS NULL OR
            clock_timestamp()<create_time+make_interval(secs=>(task_detail->>'max_runtime_seconds')::int))
        """;

    private static DataParameter[] Identity(Dispatch task) =>
        [new("id", task.Id), new("node", task.Node), new("token", task.Token)];

    private async Task<T> ExecuteAsync<T>(Func<DataConnection, Task<T>> action, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            await using var db = new DataConnection(_options);
            return await action(db);
        }
        catch (Exception ex) when (ex is not (DispatchLostException or OperationCanceledException or KDbException))
        {
            throw new KDbException("渠道轮次数据库操作失败", ex);
        }
    }

    /// <summary>下行流可能先于 admin 的 pushed 更新到达。只对同一代的 pushing 短暂等待。</summary>
    internal async Task<bool> ClaimAsync(Dispatch task, CancellationToken ct)
    {
        // 格隆汇重派接续已提交的页，其他列表仍从头开始。仅保留与原任务断点一致的进度。
        const string claim = $$"""
            UPDATE sys_task SET status='running',extra=CASE
                WHEN extra ? 'live_cursor' AND task_detail->'execution'->>'source_adapter'='{{GlhLiveList.Code}}'
                THEN (extra-'failed_page'-'list_stop_reason') || CASE WHEN extra->>'live_cursor'='0'
                    THEN '{"list_complete":true,"list_stop_reason":"completed"}'::jsonb ELSE '{}'::jsonb END
                ELSE extra-'completed_pages'-'failed_page'-'list_complete'-'list_stop_reason' END,
                update_time=now() WHERE
            """ + " " + Owner + " AND status='pushed'";
        const string state = "SELECT status FROM sys_task WHERE " + Owner;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var result = await ExecuteAsync(async db =>
            {
                if (await db.ExecuteAsync(claim, ct, Identity(task)) == 1)
                {
                    return "claimed";
                }
                return await db.ExecuteAsync<string?>(state, ct, Identity(task));
            }, ct);
            if (result is not ("pushing" or "pushed"))
            {
                return result == "claimed";
            }
            await Task.Delay(100, ct);
        }
        return false;
    }

    /// <summary>只接受调度器当前能生成的列表轮，禁用渠道和异常任务交给失败路径处理。</summary>
    internal async Task<ChannelRound> LoadAsync(Dispatch task, CancellationToken ct)
    {
        const string sql = """
            SELECT t.create_time,c.id,(t.task_detail->>'batch_limit')::int,
                   c.source_adapter,c.detail_adapter,c.write_mode,(t.task_detail->'execution')::text,
                   CASE WHEN t.task_detail->>'max_runtime_seconds' IS NOT NULL THEN
                       t.create_time + make_interval(secs=>(t.task_detail->>'max_runtime_seconds')::int) - clock_timestamp() END,
                   t.extra->>'live_cursor'
            FROM sys_task t JOIN channel c ON c.id=(t.task_detail->>'channel_id')::bigint
            WHERE t.id=@id AND t.node_id=@node AND t.extra->>'dispatch_token'=@token
              AND t.status='running' AND t.task_type='channel_round'
              AND t.task_detail->>'round_type'='list' AND c.status='active'
            """;
        var rows = await ExecuteAsync(db => db.QueryToListAsync(
            reader => (Round: new ChannelRound(task, reader.GetDateTime(0), reader.GetInt64(1), reader.GetInt32(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5))
            {
                Remaining = reader.IsDBNull(7) ? null : reader.GetFieldValue<TimeSpan>(7),
            },
                Snapshot: reader.IsDBNull(6) ? null : reader.GetString(6), Cursor: reader.IsDBNull(8) ? null : reader.GetString(8)), sql, ct, Identity(task)), ct);
        var (round, snapshot, cursor) = rows.SingleOrDefault();
        if (round is not { Limit: > 0 })
        {
            throw new InvalidOperationException("任务或渠道当前不可执行");
        }
        // 仅已存在的旧任务允许回读当前渠道配置。损坏的新快照必须失败。
        if (snapshot is null)
        {
            return round;
        }
        var execution = JsonSerializer.Deserialize<ChannelExecution>(snapshot, ChannelExecution.Json)
            ?? throw new InvalidOperationException("任务快照无效");
        execution.Validate();
        if (execution.Crawl?.BatchLimit is { } limit && limit != round.Limit)
        {
            throw new InvalidOperationException("任务上限与规则不一致");
        }
        if (execution.SourceAdapter == GlhLiveList.Code && cursor is not null)
        {
            if (!long.TryParse(cursor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                throw new InvalidOperationException("快讯断点无效");
            }
            round = round with { LiveCursor = value };
        }
        return round with
        {
            Source = execution.SourceAdapter,
            Detail = execution.DetailAdapter,
            Mode = execution.WriteMode,
            Crawl = execution.Crawl
        };
    }

    /// <summary>主机许可可能等待很久。发出请求前重新核实派发，不能用渠道状态推断已在途任务被取消。</summary>
    public async Task CheckOwnerAsync(Dispatch task, CancellationToken ct)
    {
        const string sql = "SELECT EXISTS(SELECT 1 FROM sys_task WHERE " + Owner + " AND status='running')";
        if (!await ExecuteAsync(db => db.ExecuteAsync<bool>(sql, ct, Identity(task)), ct))
        {
            throw new DispatchLostException();
        }
    }

    /// <summary>列表与详情使用同一写入模式，覆盖时各自指定冲突键及保留字段。</summary>
    private static string Conflict(string mode, string overwrite) => mode switch
    {
        "overwrite" => overwrite,
        "skip" => "ON CONFLICT DO NOTHING",
        "append" => "",
        _ => throw new InvalidOperationException("未知写入模式"),
    };

    /// <summary>进度更新同时锁定任务行，保证取消、重派与本批数据提交之间有确定顺序。</summary>
    private Task<T> BatchAsync<T>(Dispatch task, Func<DataConnection, Task<T>> write, CancellationToken ct) =>
        ExecuteAsync(async db =>
        {
            await using var transaction = await db.BeginTransactionAsync(ct);
            T result;
            try
            {
                const string touch = "UPDATE sys_task SET update_time=now() WHERE " + Owner + " AND status='running'";
                if (await db.ExecuteAsync(touch, ct, Identity(task)) != 1)
                {
                    throw new DispatchLostException();
                }
                result = await write(db);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                if (ex is not (DispatchLostException or OperationCanceledException))
                {
                    throw new KDbException("渠道批次已回滚", ex) { RolledBack = true };
                }
                throw;
            }
            // 仅业务失败且回滚成功时才能标记 RolledBack。提交失败交给外层保留驱动错误。
            await transaction.CommitAsync(ct);
            return result;
        }, ct);

    /// <summary>仅写运行系终态，fail_count 与重派仍由 admin 维护。</summary>
    internal Task<int> FinishAsync(Dispatch task, string? error, CancellationToken ct)
    {
        const string sql = """
            UPDATE sys_task SET status=@status, update_time=now(),
              extra=CASE WHEN @error::text IS NULL THEN extra-'last_error'
                         ELSE extra || jsonb_build_object('last_error',@error::text) END
            WHERE status='running' AND
            """ + " " + Owner;
        return ExecuteAsync(db => db.ExecuteAsync(sql, ct,
            [.. Identity(task), new("status", error is null ? "success" : "run_failed"), new("error", error)]), ct);
    }
}
