using System.Runtime.ExceptionServices;
using KSpider.Crawler.Channel;
using LinqToDB.Data;
using Npgsql;

namespace KSpider.Crawler.Repository;

internal sealed partial class RoundRepository
{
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
            catch (PostgresException ex) when (!ct.IsCancellationRequested && IsRowRejection(ex.SqlState))
            {
                // 仅撤回详情插入。任务锁仍在，隔离失败、资源不匹配均交给外层回滚。
                await db.RestoreAndRecordAsync("ROLLBACK TO SAVEPOINT detail_write", ex, async () =>
                {
                    if (await db.ExecuteAsync("""
                        UPDATE data_source SET exec_status='pending',retry_queued_at=clock_timestamp(),update_time=now()
                        WHERE id=@source AND channel_id=@channel AND exec_status='running'
                        """, ct, new DataParameter("source", source.Id), new DataParameter("channel", source.ChannelId)) != 1)
                    {
                        // 未能归还原资源时没有可登记的隔离，保留原始拒写与调用栈。
                        ExceptionDispatchInfo.Throw(ex);
                    }
                    await IsolateAsync(db, source.Id, ex.SqlState, ct);
                }, ct);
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

    /// <summary>仅详情插入中的数据异常、约束冲突和显式拒写可按行隔离，连接或事务异常须向外传播。</summary>
    private static bool IsRowRejection(string state) =>
        state.StartsWith("22", StringComparison.Ordinal) ||
        state.StartsWith("23", StringComparison.Ordinal) || state == "P0001";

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
}
