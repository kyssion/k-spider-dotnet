using System.Globalization;
using System.Text.Json;
using KSpider.Grpc.Execution;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using LinqToDB.Data;

namespace KSpider.Crawler.Repository;

/// <summary>详情始终依赖资源行的快照，避免配置调整改变已入库资源的写入语义。</summary>
internal sealed record Resource(long Id, long ChannelId, string Key, string Detail, string Mode, byte[] Raw,
    string Source, string? RuleJson, DateTimeOffset QueuedAt, DateTimeOffset Cutoff);

internal sealed partial class RoundRepository
{
    /// <summary>单次批量参数化写入。先对 skip 排除存量再截取；append 重派仍只处理原窗口内的前 N 条。</summary>
    internal Task<int> SaveListAsync(ChannelRound round, string prefix, IReadOnlyList<Listing> rows, CancellationToken ct, int? discovered = null)
    {
        // 候选计数和落库共享同一份快照，区分因预算遗漏的新键与已经保存的旧键。
        var limit = round.Crawl?.DiscoveryLimit ?? round.Limit;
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
            var hit = round.Mode == "skip" && eligible >= limit;
            // 任务行已在批次入口按代次锁定。重派保留前次已提交的产出，失败批次不增加任何计数。
            await db.ExecuteAsync("""
                UPDATE sys_task SET extra=extra || jsonb_build_object(
                    'discovered',coalesce((extra->>'discovered')::bigint,0)+@seen,
                    'unique_links',coalesce((extra->>'unique_links')::bigint,0)+@links,
                    'listed',coalesce((extra->>'listed')::bigint,0)+@changed,
                    'unlisted',coalesce((extra->>'unlisted')::bigint,0)+@unlisted,
                    'discovery_limit_hit',coalesce(extra->>'discovery_limit_hit'='true',false) OR @hit,
                    'scan_capped',coalesce(extra->>'scan_capped'='true',false) OR @capped)
                WHERE id=@id
                """, ct, new DataParameter("id", round.Dispatch.Id), new DataParameter("seen", discovered ?? rows.Count),
                new DataParameter("links", rows.Count), new DataParameter("changed", changed),
                new DataParameter("unlisted", hit ? eligible - limit : 0), new DataParameter("hit", hit),
                new DataParameter("capped", rows.Count >= ChannelRound.ScanLimit));
            return changed;
        }, ct);
    }

    private static string Conflict(string mode, string overwrite) => mode switch
    {
        "overwrite" => overwrite,
        "skip" => "ON CONFLICT DO NOTHING",
        "append" => "",
        _ => throw new InvalidOperationException("未知写入模式"),
    };

    /// <summary>渠道同一时刻只有一个任务。中断留下的 running 行由下一次持有派发权的轮次接管。</summary>
    internal Task<Resource?> TakeAsync(ChannelRound round, CancellationToken ct, Resource? after = null,
        string[]? hosts = null, string[]? adapters = null)
    {
        const string sql = """
            UPDATE data_source SET exec_status='running',update_time=now()
            WHERE id=(
              SELECT id FROM data_source WHERE channel_id=@channel AND exec_status<>'success'
              AND (coalesce(retry_queued_at,pending_since,create_time),id) >
                  (coalesce(@after::timestamptz,'-infinity'::timestamptz),@afterId)
              AND coalesce(retry_queued_at,pending_since,create_time)<=coalesce(@cutoff::timestamptz,statement_timestamp())
              AND (NOT (extra ? 'wait_host') OR
                (adapter=ANY(@adapters::text[]) AND detail_adapter=ANY(@adapters::text[]) AND
                (extra->>'wait_host'='' OR extra->>'wait_host'=ANY(@hosts::text[]))))
              AND (exec_status IN ('pending','running') OR
                (exec_status='failed' AND coalesce((extra->>'next_retry_at')::timestamptz,'-infinity'::timestamptz)
                    <=coalesce(@cutoff::timestamptz,statement_timestamp())))
              ORDER BY coalesce(retry_queued_at,pending_since,create_time),id LIMIT 1 FOR UPDATE)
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
                new DataParameter("hosts", hosts ?? []), new DataParameter("adapters", adapters ?? []));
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

    /// <summary>只在详情成功落库后标记资源成功。任一步失败同时回滚，下一轮可以安全重试。</summary>
    internal Task SaveDetailAsync(Dispatch task, Resource source, Uri address, byte[] raw, CancellationToken ct)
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
            UPDATE sys_task SET extra=extra || jsonb_build_object(
                'added',coalesce((extra->>'added')::bigint,0)+(NOT existed)::int,
                'updated',coalesce((extra->>'updated')::bigint,0)+existed::int)
            FROM (SELECT EXISTS(SELECT 1 FROM data_detail WHERE source_id=@source AND record_key=@key) AS existed) prior
            WHERE sys_task.id=@task AND EXISTS(SELECT 1 FROM written)
            """;
        return BatchAsync(task, async db =>
        {
            await db.ExecuteAsync(sql, ct, new DataParameter("task", task.Id), new DataParameter("channel", source.ChannelId),
                new DataParameter("source", source.Id), new DataParameter("key", source.Key),
                new DataParameter("url", address.AbsoluteUri), new DataParameter("adapter", source.Detail),
                new DataParameter("raw", raw), new DataParameter("mode", source.Mode));
            return await db.ExecuteAsync(success, ct, new DataParameter("source", source.Id),
                new DataParameter("channel", source.ChannelId)) == 1
                ? 1 : throw new DispatchLostException();
        }, ct);
    }

    /// <summary>只记录数据错误，保留原始条目和历史详情。存储异常和取消不得进入此路径。</summary>
    internal Task FailAsync(Dispatch task, Resource source, string reason, CancellationToken ct)
    {
        const string sql = """
            UPDATE data_source SET exec_status='failed',retry_queued_at=clock_timestamp(),update_time=now(),
              extra=(extra-'wait_host') || jsonb_build_object(
                'fail_count',COALESCE((extra->>'fail_count')::int,0)+1,
                'last_error',@reason::text,
                'next_retry_at',now()+interval '1 minute' *
                    LEAST(60,power(2,LEAST(6,COALESCE((extra->>'fail_count')::int,0)))))
            WHERE id=@source AND channel_id=@channel AND exec_status='running'
            """;
        return BatchAsync(task, db => db.ExecuteAsync(sql, ct, new DataParameter("source", source.Id),
            new DataParameter("channel", source.ChannelId), new DataParameter("reason", reason)), ct);
    }
}
