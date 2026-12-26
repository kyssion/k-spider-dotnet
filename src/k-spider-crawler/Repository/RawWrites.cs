using System.Globalization;
using System.Text.Json;
using KSpider.Grpc.Execution;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using LinqToDB.Data;
using Npgsql;

namespace KSpider.Crawler.Repository;

/// <summary>详情始终依赖资源行的快照，避免配置调整改变已入库资源的写入语义。</summary>
internal sealed record Resource(long Id, long ChannelId, string Key, string Detail, string Mode, byte[] Raw,
    string Source, string? RuleJson, DateTimeOffset QueuedAt, DateTimeOffset Cutoff);

/// <summary>页进度仅在对应资源提交时生效，剩余配额按本次派发累计。</summary>
internal sealed record PageProgress(int Number, int Remaining, bool Capped, bool Complete, long? LiveCursor = null, bool Inline = false);

internal sealed partial class RoundRepository
{
    /// <summary>单次批量参数化写入。先对 skip 排除存量再截取；append 重派仍只处理原窗口内的前 N 条。</summary>
    internal Task<int> SaveListAsync(ChannelRound round, string prefix, IReadOnlyList<Listing> rows, CancellationToken ct, int? discovered = null,
        PageProgress? progress = null)
    {
        // 候选计数和落库共享同一份快照，区分因预算遗漏的新键与已经保存的旧键。
        var limit = progress?.Remaining ?? round.Crawl?.DiscoveryLimit ?? round.Limit;
        const string insert = """
            WITH candidates AS MATERIALIZED (
              SELECT incoming.* FROM unnest(@keys::text[],@payloads::bytea[],@extras::text[])
                WITH ORDINALITY AS incoming(key,raw,snapshot,pos)
              WHERE (@mode<>'append' OR incoming.pos<=@limit)
                AND (@mode='overwrite' OR NOT EXISTS (
                  SELECT 1 FROM data_source s WHERE s.channel_id=@channel AND s.record_key=incoming.key))
            ), written AS (
              INSERT INTO data_source AS current_row
                  (channel_id,record_key,adapter,raw,detail_adapter,write_mode,extra,pending_since,update_time)
              SELECT @channel,key,@source,raw,@detail,@mode,snapshot::jsonb,now(),now()
              FROM candidates ORDER BY pos LIMIT @limit
            """;
        // overwrite 重新抓取成功资源，不能抹掉候重试行的失败次数与退避时间。
        const string overwrite = """
            ON CONFLICT (channel_id,record_key) DO UPDATE SET
              raw=excluded.raw, adapter=excluded.adapter, detail_adapter=excluded.detail_adapter,
              write_mode=excluded.write_mode, update_time=now(),
              pending_since=CASE WHEN current_row.exec_status='success' THEN now()
                  ELSE coalesce(current_row.pending_since,current_row.create_time) END,
              retry_queued_at=CASE WHEN current_row.exec_status<>'success' THEN current_row.retry_queued_at END,
              extra=(current_row.extra-'crawl'-'wait_host') || excluded.extra,
              exec_status=CASE WHEN current_row.exec_status='failed' THEN 'failed' ELSE 'pending' END
            """;
        var sql = insert + " " + Conflict(round.Mode, overwrite) + """
             RETURNING 1)
            SELECT (SELECT count(*)::int FROM candidates),count(*)::int FROM written
            """;
        var keys = rows.Select(row => round.Key(prefix, row.Address)).ToArray();
        var payloads = rows.Select(row => row.Raw).ToArray();
        // 保留实际发现页作为相对链接基址。每页只生成一次 JSON，避免重复序列化大批条目。
        var extras = rows.Select(row => row.Page?.AbsoluteUri ?? "").Distinct().ToDictionary(page => page,
            page => round.Crawl is null ? "{}" : JsonSerializer.Serialize(new
            {
                // 独立预算只参与本次发现。回填不需要它，保留旧版也能读取的详情快照。
                crawl = round.Crawl with { ListUrl = page.Length > 0 ? page : round.Crawl.ListUrl, DiscoveryLimit = null },
            }, ChannelExecution.Json));
        var snapshots = rows.Select(row => extras[row.Page?.AbsoluteUri ?? ""]).ToArray();
        return BatchAsync(round.Dispatch, async db =>
        {
            var (eligible, changed) = (await db.QueryToListAsync(r => (r.GetInt32(0), r.GetInt32(1)), sql, ct,
                new DataParameter("channel", round.ChannelId), new DataParameter("source", round.Source),
                new DataParameter("detail", round.Detail), new DataParameter("mode", round.Mode),
                new DataParameter("keys", keys), new DataParameter("payloads", payloads),
                new DataParameter("extras", snapshots), new DataParameter("limit", limit))).Single();
            if (round.Mode == "overwrite" && changed > 0)
            {
                // 覆盖后立即清理失效版本，即使后续原文又变回原值，也不能复活旧暂停编号。
                await db.ExecuteAsync($"""
                    DELETE FROM sys_detail_fault f USING data_source s
                    WHERE f.source_id=s.id AND s.channel_id=@channel AND s.record_key=ANY(@keys::text[])
                        AND f.input_hash<>{DetailInputs.Hash}
                    """, ct, new DataParameter("channel", round.ChannelId), new DataParameter("keys", keys));
            }
            var hit = round.Mode == "skip" && eligible > 0 && eligible >= limit;
            await ReportAsync(db, round, discovered ?? rows.Count, rows.Count, changed, hit ? eligible - limit : 0, hit, progress, false, ct);
            return changed;
        }, ct);
    }

    /// <summary>用新资源的 RETURNING 行写入同键详情，重复键不重复加工。进度只随整页事务一起提交。</summary>
    internal Task<int> SaveFlashAsync(ChannelRound round, IReadOnlyList<Listing> rows, int discovered,
        PageProgress progress, CancellationToken ct) => BatchAsync(round.Dispatch, async db =>
    {
        const string sql = """
            WITH inserted AS (
                INSERT INTO data_source(channel_id,record_key,adapter,raw,detail_adapter,write_mode,exec_status,extra)
                SELECT @channel,k,@source,raw,@detail,'skip','success',@snapshot::jsonb
                FROM unnest(@keys::text[],@payloads::bytea[]) WITH ORDINALITY AS incoming(k,raw,pos)
                ORDER BY pos ON CONFLICT (channel_id,record_key) DO NOTHING
                RETURNING id,record_key,raw
            ), details AS (
                INSERT INTO data_detail(channel_id,source_id,record_key,fetch_url,adapter,raw,write_mode,exec_status)
                SELECT @channel,id,record_key,@url,@detail,raw,'skip','success' FROM inserted ORDER BY id
                RETURNING 1
            )
            SELECT (SELECT count(*)::int FROM inserted),count(*)::int FROM details
            """;
        var address = rows.Count > 0 ? rows[0].Page!.AbsoluteUri : round.Crawl!.ListUrl;
        var snapshot = JsonSerializer.Serialize(new { crawl = round.Crawl }, ChannelExecution.Json);
        var (sources, details) = (await db.QueryToListAsync(r => (r.GetInt32(0), r.GetInt32(1)), sql, ct,
            new DataParameter("channel", round.ChannelId), new DataParameter("source", round.Source),
            new DataParameter("detail", round.Detail), new DataParameter("snapshot", snapshot), new DataParameter("url", address),
            new DataParameter("keys", rows.Select(row => round.Key("web", row.Address)).ToArray()),
            new DataParameter("payloads", rows.Select(row => row.Raw).ToArray()))).Single();
        if (sources != details)
        {
            throw new InvalidOperationException("快讯资源与原文写入数量不同");
        }
        await ReportAsync(db, round, discovered, rows.Count, sources, 0, false, progress, true, ct);
        return sources;
    }, ct);

    /// <summary>重派保留已提交产出。快讯没有后续回填步骤，新增详情在本页计入。</summary>
    private static async Task ReportAsync(DataConnection db, ChannelRound round, int discovered, int links,
        int changed, int unlisted, bool hit, PageProgress? progress, bool inline, CancellationToken ct)
    {
        await db.ExecuteAsync("""
                UPDATE sys_task SET extra=extra || jsonb_build_object(
                    'discovered',coalesce((extra->>'discovered')::bigint,0)+@seen,
                    'unique_links',coalesce((extra->>'unique_links')::bigint,0)+@links,
                    'listed',coalesce((extra->>'listed')::bigint,0)+@changed,
                    'unlisted',coalesce((extra->>'unlisted')::bigint,0)+@unlisted,
                    'discovery_limit_hit',coalesce(extra->>'discovery_limit_hit'='true',false) OR @hit,
                    'scan_capped',coalesce(extra->>'scan_capped'='true',false) OR @capped)
                    || CASE WHEN @page>0 THEN jsonb_build_object('completed_pages',@page,
                         'list_complete',@complete AND NOT @capped,'list_stop_reason',
                         CASE WHEN @capped THEN 'scan_limit' WHEN @complete THEN 'completed' END)
                        ELSE jsonb_build_object() END
                    || CASE WHEN @inline THEN jsonb_build_object('added',coalesce((extra->>'added')::bigint,0)+@changed)
                         ELSE '{}'::jsonb END
                    || CASE WHEN @cursor::bigint IS NULL THEN '{}'::jsonb ELSE jsonb_build_object('live_cursor',@cursor::bigint) END
                WHERE id=@id
                """, ct, new DataParameter("id", round.Dispatch.Id), new DataParameter("inline", inline),
                new DataParameter("cursor", progress?.LiveCursor), new DataParameter("seen", discovered),
                new DataParameter("links", links), new DataParameter("changed", changed),
                new DataParameter("unlisted", unlisted), new DataParameter("hit", hit),
                new DataParameter("capped", progress?.Capped ?? links >= ChannelRound.ScanLimit),
                new DataParameter("page", progress?.Number ?? 0), new DataParameter("complete", progress?.Complete ?? false));
    }

    /// <summary>包括首屏失败，保留此前已提交的计数并记录本代的中断位置。</summary>
    internal Task RecordFailedPageAsync(Dispatch task, int page, CancellationToken ct, string reason = "read_error") =>
        BatchAsync(task, db => db.ExecuteAsync("""
            UPDATE sys_task SET extra=(extra-'failed_page') || jsonb_strip_nulls(jsonb_build_object(
                'completed_pages',coalesce((extra->>'completed_pages')::int,0),
                'failed_page',CASE WHEN @reason<>'unknown' THEN @page END,
                'list_complete',false,'list_stop_reason',@reason::text))
            WHERE id=@id AND coalesce((extra->>'completed_pages')::int,0)<@page
            """, ct, new DataParameter("page", page), new DataParameter("id", task.Id), new DataParameter("reason", reason)), ct);

    private static string Conflict(string mode, string overwrite) => mode switch
    {
        "overwrite" => overwrite,
        "skip" => "ON CONFLICT DO NOTHING",
        "append" => "",
        _ => throw new InvalidOperationException("未知写入模式"),
    };

    /// <summary>渠道同一时刻只有一个任务。中断留下的 running 行由下一次持有派发权的轮次接管。</summary>
    internal Task<Resource?> TakeAsync(ChannelRound round, CancellationToken ct, Resource? after = null,
        string[]? hosts = null, string[]? adapters = null, string[]? blockedHosts = null)
    {
        const string cutoff = "coalesce(@cutoff::timestamptz,statement_timestamp())";
        var sql = $"""
            UPDATE data_source SET exec_status='running',update_time=now()
            WHERE id=(
              SELECT s.id FROM data_source s WHERE s.channel_id=@channel AND s.exec_status<>'success'
              -- 与规则解析器相同，未指定详情主机时沿用发现页。过滤只用于本次避让，网关仍逐条校验。
              AND (cardinality(@blocked::text[])=0 OR {DetailInputs.TargetHost}<>ALL(@blocked::text[]))
              AND {DetailInputs.Eligible(cutoff)}
              AND ({DetailInputs.QueueTime},id) >
                  (coalesce(@after::timestamptz,'-infinity'::timestamptz),@afterId)
              AND (NOT (extra ? 'wait_host') OR
                (adapter=ANY(@adapters::text[]) AND detail_adapter=ANY(@adapters::text[]) AND
                (extra->>'wait_host'='' OR extra->>'wait_host'=ANY(@hosts::text[]))))
              -- 已持有任务行锁，不能再排队等资源锁而阻塞取消。跳过的行保留原位置，后续轮次补领。
              ORDER BY {DetailInputs.QueueTime},id LIMIT 1 FOR UPDATE OF s SKIP LOCKED)
            RETURNING id,channel_id,record_key,detail_adapter,write_mode,raw,adapter,(extra->'crawl')::text,
                coalesce(retry_queued_at,pending_since,create_time),coalesce(@cutoff::timestamptz,statement_timestamp())
            """;
        return BatchAsync(round.Dispatch, async db =>
        {
            var rows = await db.QueryToListAsync(reader => new Resource(reader.GetInt64(0), reader.GetInt64(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4), (byte[])reader.GetValue(5),
                reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetFieldValue<DateTimeOffset>(8), reader.GetFieldValue<DateTimeOffset>(9)),
                sql, ct, new DataParameter("channel", round.ChannelId), new DataParameter("afterId", after?.Id ?? 0L),
                new DataParameter("after", after?.QueuedAt.ToString("O", CultureInfo.InvariantCulture)),
                new DataParameter("cutoff", after?.Cutoff.ToString("O", CultureInfo.InvariantCulture)),
                new DataParameter("hosts", hosts ?? []), new DataParameter("adapters", adapters ?? []),
                new DataParameter("blocked", blockedHosts ?? []));
            return rows.SingleOrDefault();
        }, ct);
    }

    /// <summary>能力缺失不计入来源失败。保留旧快照，下一位持有者仍须通过网关的域名检查。</summary>
    internal Task DeferAsync(Dispatch task, Resource source, string host, CancellationToken ct) =>
        BatchAsync(task, db => db.ExecuteAsync("""
            UPDATE data_source SET exec_status='pending',update_time=now(),
                extra=extra || jsonb_build_object('wait_host',@host::text)
            WHERE id=@source AND channel_id=@channel AND exec_status='running'
            """, ct, new DataParameter("host", host), new DataParameter("source", source.Id),
            new DataParameter("channel", source.ChannelId)), ct);

    /// <summary>未发出请求时保留待办顺序和原有内容重试记录，供冷却结束后重新领取。</summary>
    internal Task ReturnPendingAsync(Dispatch task, Resource source, CancellationToken ct) =>
        BatchAsync(task, db => db.ExecuteAsync("""
            UPDATE data_source SET exec_status='pending',update_time=now()
            WHERE id=@source AND channel_id=@channel AND exec_status='running'
            """, ct, new DataParameter("source", source.Id), new DataParameter("channel", source.ChannelId)), ct);

    /// <summary>仅详情语句明确拒绝单行时返回 false。其他存储故障回滚整笔事务。</summary>
    internal Task<bool> SaveDetailAsync(Dispatch task, Resource source, Uri address, byte[] raw, CancellationToken ct)
    {
        const string insert = """
            INSERT INTO data_detail (channel_id,source_id,record_key,fetch_url,adapter,raw,write_mode,update_time)
            VALUES (@channel,@source,@key,@url,@adapter,@raw,@mode,now())
            """;
        const string overwrite = """
            ON CONFLICT (source_id,record_key) DO UPDATE SET
              raw=excluded.raw,fetch_url=excluded.fetch_url,adapter=excluded.adapter,
              write_mode=excluded.write_mode,update_time=now()
            """;
        const string success = """
            UPDATE data_source SET exec_status='success',pending_since=NULL,retry_queued_at=NULL,update_time=now(),
              extra=extra-'wait_host'-'fail_count'-'next_retry_at'-'last_error'
            WHERE id=@source AND channel_id=@channel AND exec_status='running'
            """;
        // 同一语句的旧快照用于区分插入与覆盖。冲突跳过没有返回行，不算成功写入。
        var sql = "WITH written AS (" + insert + " " + Conflict(source.Mode, overwrite) + """
             RETURNING id)
            SELECT EXISTS(SELECT 1 FROM data_detail WHERE source_id=@source AND record_key=@key)
            WHERE EXISTS(SELECT 1 FROM written)
            """;
        return BatchAsync(task, async db =>
        {
            await db.ExecuteAsync("SAVEPOINT detail_write", ct);
            List<bool> written;
            try
            {
                written = await db.QueryToListAsync(r => r.GetBoolean(0), sql, ct,
                    new DataParameter("channel", source.ChannelId), new DataParameter("source", source.Id),
                    new DataParameter("key", source.Key), new DataParameter("url", address.AbsoluteUri),
                    new DataParameter("adapter", source.Detail), new DataParameter("raw", raw), new DataParameter("mode", source.Mode));
            }
            catch (PostgresException ex) when (!ct.IsCancellationRequested &&
                (ex.SqlState.StartsWith("22", StringComparison.Ordinal) ||
                 ex.SqlState.StartsWith("23", StringComparison.Ordinal) || ex.SqlState == "P0001"))
            {
                // 仅撤回详情插入。任务锁仍在，隔离失败、资源不匹配均交给外层回滚。
                await db.ExecuteAsync("ROLLBACK TO SAVEPOINT detail_write", ct);
                if (await db.ExecuteAsync("""
                    UPDATE data_source SET exec_status='pending',retry_queued_at=clock_timestamp(),update_time=now()
                    WHERE id=@source AND channel_id=@channel AND exec_status='running'
                    """, ct, new DataParameter("source", source.Id), new DataParameter("channel", source.ChannelId)) != 1)
                {
                    throw;
                }
                await IsolateAsync(db, source.Id, ex.SqlState, ct);
                return false;
            }

            // 统计和资源更新的异常不能被当成单条拒写；冲突跳过也要清掉之前的隔离。
            if (written.Count > 0)
            {
                await db.ExecuteAsync("""
                    UPDATE sys_task SET extra=extra || jsonb_build_object(
                        'added',coalesce((extra->>'added')::bigint,0)+(NOT @existed)::int,
                        'updated',coalesce((extra->>'updated')::bigint,0)+@existed::int)
                    WHERE id=@task
                    """, ct, new DataParameter("task", task.Id), new DataParameter("existed", written.Single()));
            }
            await db.ExecuteAsync("DELETE FROM sys_detail_fault WHERE source_id=@source", ct, new DataParameter("source", source.Id));
            return await db.ExecuteAsync(success, ct, new DataParameter("source", source.Id),
                new DataParameter("channel", source.ChannelId)) == 1
                ? true : throw new DispatchLostException();
        }, ct);
    }

    /// <summary>同一输入累计退避，换版重新分配编号，过期页面不能恢复新版本。</summary>
    private static async Task IsolateAsync(DataConnection db, long sourceId, string state, CancellationToken ct)
    {
        await db.ExecuteAsync($"""
            DELETE FROM sys_detail_fault f USING data_source s
            WHERE s.id=@source AND f.source_id=s.id AND f.input_hash<>{DetailInputs.Hash}
            """, ct, new DataParameter("source", sourceId));
        await db.ExecuteAsync($"""
            INSERT INTO sys_detail_fault AS f(source_id,input_hash,attempts,last_error,next_attempt_at)
            SELECT s.id,{DetailInputs.Hash},1,@reason,clock_timestamp()+interval '5 seconds'
            FROM data_source s WHERE s.id=@source
            ON CONFLICT (source_id) DO UPDATE SET attempts=f.attempts+1,last_error=excluded.last_error,
              update_time=clock_timestamp(),next_attempt_at=CASE WHEN f.attempts<4
                THEN clock_timestamp()+interval '5 seconds'*power(2,f.attempts) END
            """, ct, new DataParameter("source", sourceId), new DataParameter("reason", $"详情写入被拒绝（SQLSTATE {state}）"));
    }

    /// <summary>只记录数据错误，保留原始条目和历史详情。存储异常和取消不得进入此路径。</summary>
    internal Task FailAsync(Dispatch task, Resource source, string reason, CancellationToken ct)
    {
        // 请求期间计数可能被外部修改。锁定当前行再判定，异常行保持可诊断，修复后仍可从原位置接管。
        const string sql = $"""
            WITH checked AS (
                SELECT s.id,{DetailInputs.FailureCount} AS failures FROM data_source s
                WHERE s.id=@source AND s.channel_id=@channel AND s.exec_status='running' FOR UPDATE
            )
            UPDATE data_source s SET exec_status='failed',retry_queued_at=clock_timestamp(),update_time=now(),
              extra=(s.extra-'wait_host') || jsonb_build_object(
                'fail_count',c.failures+1,
                'last_error',@reason::text,
                'next_retry_at',now()+interval '1 minute' * LEAST(60,power(2,LEAST(6,c.failures))))
            FROM checked c WHERE s.id=c.id AND c.failures IS NOT NULL
            """;
        return BatchAsync(task, db => db.ExecuteAsync(sql, ct, new DataParameter("source", source.Id),
            new DataParameter("channel", source.ChannelId), new DataParameter("reason", reason)), ct);
    }
}
