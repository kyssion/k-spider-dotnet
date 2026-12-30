using System.Globalization;
using KSpider.Crawler.Channel;
using LinqToDB.Data;

namespace KSpider.Crawler.Repository;

/// <summary>详情始终依赖资源行的快照，避免配置调整改变已入库资源的写入语义。</summary>
internal sealed record Resource(long Id, long ChannelId, string Key, string Detail, string Mode, byte[] Raw,
    string Source, string? RuleJson, DateTimeOffset QueuedAt, DateTimeOffset Cutoff);

internal sealed partial class RoundRepository
{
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
