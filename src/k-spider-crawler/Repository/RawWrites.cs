using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using LinqToDB.Data;

namespace KSpider.Crawler.Repository;

/// <summary>详情始终依赖资源行的快照，避免配置调整改变已入库资源的写入语义。</summary>
internal sealed record Resource(long Id, long ChannelId, string Key, string Detail, string Mode, byte[] Raw);

internal sealed partial class RoundRepository
{
    /// <summary>单次批量参数化写入。先对 skip 排除存量再截取；append 重派仍只处理原窗口内的前 N 条。</summary>
    internal Task<int> SaveListAsync(ChannelRound round, string prefix, IReadOnlyList<Listing> rows, CancellationToken ct)
    {
        const string insert = """
            INSERT INTO data_source AS current_row
                (channel_id,record_key,adapter,raw,detail_adapter,write_mode,update_time)
            SELECT @channel,incoming.key,@source,incoming.raw,@detail,@mode,now()
            FROM unnest(@keys::text[],@payloads::bytea[]) WITH ORDINALITY AS incoming(key,raw,pos)
            WHERE (@mode<>'append' OR incoming.pos<=@limit)
              AND (@mode='overwrite' OR NOT EXISTS (
                SELECT 1 FROM data_source s WHERE s.channel_id=@channel AND s.record_key=incoming.key))
            ORDER BY incoming.pos LIMIT @limit
            """;
        // overwrite 重新抓取成功资源，不能抹掉候重试行的失败次数与退避时间。
        const string overwrite = """
            ON CONFLICT (channel_id,record_key) DO UPDATE SET
              raw=excluded.raw, adapter=excluded.adapter, detail_adapter=excluded.detail_adapter,
              write_mode=excluded.write_mode, update_time=now(),
              exec_status=CASE WHEN current_row.exec_status='failed' THEN 'failed' ELSE 'pending' END
            """;
        var sql = insert + " " + Conflict(round.Mode, overwrite);
        var keys = rows.Select(row => round.Key(prefix, row.Address)).ToArray();
        var payloads = rows.Select(row => row.Raw).ToArray();
        return BatchAsync(round.Dispatch, db => db.ExecuteAsync(sql, ct,
            new DataParameter("channel", round.ChannelId), new DataParameter("source", round.Source),
            new DataParameter("detail", round.Detail), new DataParameter("mode", round.Mode),
            new DataParameter("keys", keys), new DataParameter("payloads", payloads),
            new DataParameter("limit", round.Limit)), ct);
    }

    private static string Conflict(string mode, string overwrite) => mode switch
    {
        "overwrite" => overwrite,
        "skip" => "ON CONFLICT DO NOTHING",
        "append" => "",
        _ => throw new InvalidOperationException("未知写入模式"),
    };

    /// <summary>渠道同一时刻只有一个任务。中断留下的 running 行由下一次持有派发权的轮次接管。</summary>
    internal Task<Resource?> TakeAsync(ChannelRound round, CancellationToken ct, long afterId = 0)
    {
        const string sql = """
            UPDATE data_source SET exec_status='running',update_time=now()
            WHERE id=(
              SELECT id FROM data_source WHERE channel_id=@channel AND id>@afterId
              AND (exec_status IN ('pending','running') OR
                (exec_status='failed' AND COALESCE((extra->>'next_retry_at')::timestamptz,now())<=now()))
              ORDER BY id LIMIT 1 FOR UPDATE)
            RETURNING id,channel_id,record_key,detail_adapter,write_mode,raw
            """;
        return BatchAsync(round.Dispatch, async db =>
        {
            var rows = await db.QueryToListAsync(reader => new Resource(reader.GetInt64(0), reader.GetInt64(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4), (byte[])reader.GetValue(5)),
                sql, ct, new DataParameter("channel", round.ChannelId), new DataParameter("afterId", afterId));
            return rows.SingleOrDefault();
        }, ct);
    }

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
            UPDATE data_source SET exec_status='success',update_time=now(),
              extra=extra-'fail_count'-'next_retry_at'-'last_error'
            WHERE id=@source AND channel_id=@channel AND exec_status='running'
            """;
        var sql = insert + " " + Conflict(source.Mode, overwrite);
        return BatchAsync(task, async db =>
        {
            await db.ExecuteAsync(sql, ct, new DataParameter("channel", source.ChannelId),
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
            UPDATE data_source SET exec_status='failed',update_time=now(),extra=extra || jsonb_build_object(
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
