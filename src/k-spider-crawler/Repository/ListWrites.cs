using System.Text.Json;
using KSpider.Grpc.Execution;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using LinqToDB.Data;

namespace KSpider.Crawler.Repository;

/// <summary>页进度仅在对应资源提交时生效，剩余配额按本次派发累计。</summary>
internal sealed record PageProgress(int Number, int Remaining, bool Capped, bool Complete, long? LiveCursor = null, bool Inline = false);

internal sealed partial class RoundRepository
{
    /// <summary>单次批量参数化写入。先对 skip 排除存量再截取；append 重派仍只处理原窗口内的前 N 条。</summary>
    internal Task<int> SaveListAsync(ChannelRound round, string prefix, IReadOnlyList<Listing> rows, CancellationToken ct, int? discovered = null,
        PageProgress? progress = null)
    {
        // 全文列表必须整页写入，不能套用普通列表先截断、再排队回填的流程。
        if (progress is { Inline: true })
        {
            return SaveFlashAsync(round, prefix, rows, discovered ?? rows.Count, progress, ct);
        }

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
            await ReportAsync(db, round, discovered ?? rows.Count, rows.Count, changed, hit ? eligible - limit : 0, hit, progress, ct);
            return changed;
        }, ct);
    }

    /// <summary>用新资源的 RETURNING 行写入同键详情，重复键不重复加工。进度只随整页事务一起提交。</summary>
    private Task<int> SaveFlashAsync(ChannelRound round, string prefix, IReadOnlyList<Listing> rows, int discovered,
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
            new DataParameter("keys", rows.Select(row => round.Key(prefix, row.Address)).ToArray()),
            new DataParameter("payloads", rows.Select(row => row.Raw).ToArray()))).Single();
        if (sources != details)
        {
            throw new InvalidOperationException("快讯资源与原文写入数量不同");
        }
        await ReportAsync(db, round, discovered, rows.Count, sources, 0, false, progress, ct);
        return sources;
    }, ct);

    /// <summary>重派保留已提交产出。快讯没有后续回填步骤，新增详情在本页计入。</summary>
    private static async Task ReportAsync(DataConnection db, ChannelRound round, int discovered, int links,
        int changed, int unlisted, bool hit, PageProgress? progress, CancellationToken ct)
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
                """, ct, new DataParameter("id", round.Dispatch.Id), new DataParameter("inline", progress?.Inline == true),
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
}
