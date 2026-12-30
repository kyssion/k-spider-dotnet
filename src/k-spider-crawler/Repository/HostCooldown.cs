using KSpider.Crawler.Kernel;
using LinqToDB.Data;

namespace KSpider.Crawler.Repository;

internal sealed partial class RoundRepository : IHostPermits
{
    /// <summary>按数据库时间抢占单次许可。并发请求等待当前持有者公布响应，冷却中的重试不更新期限。</summary>
    public async Task<Guid> AcquireHostAsync(string host, CancellationToken ct)
    {
        const string claim = """
            INSERT INTO sys_host_cooldown AS h(host,lease_token,lease_until)
            VALUES (@host,@token,clock_timestamp()+interval '60 seconds')
            ON CONFLICT (host) DO UPDATE SET lease_token=@token,lease_until=clock_timestamp()+interval '60 seconds',
                cooldown_until=NULL,last_error=NULL,review_id=gen_random_uuid(),released_token=NULL
            WHERE h.lease_token IS NULL
              AND (h.cooldown_until IS NULL OR h.cooldown_until<=clock_timestamp())
            """;
        var token = Guid.NewGuid();
        var waiting = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            // 冲突更新本身也可能等待未提交的许可行。仅在数据库明确回滚后按繁忙让行。
            var acquired = await ExecuteAsync(async db =>
            {
                await using var transaction = await db.BeginTransactionAsync(ct);
                int changed;
                try
                {
                    // 设置仅对本次抢占生效，保留部署方更短的锁等待上限。
                    await db.ExecuteAsync("""
                        SELECT set_config(name,least(nullif(setting::int,0),400)::text,true)
                        FROM pg_settings WHERE name='lock_timeout'
                        """, ct);
                    changed = await db.ExecuteAsync(claim, ct,
                        new DataParameter("host", host), new DataParameter("token", token));
                }
                catch (Npgsql.PostgresException error) when (error.SqlState == Npgsql.PostgresErrorCodes.LockNotAvailable)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return 0;
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
                // 提交阶段的异常不能当成普通锁竞争，否则会在许可归属不明时继续抢占。
                await transaction.CommitAsync(ct);
                return changed;
            }, ct);
            if (acquired == 1)
            {
                // 极慢的数据库往返可能耗尽许可，必须给最长 30 秒的 HTTP 请求留足时间。
                if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(25))
                {
                    // 尚未发送请求，明确交还许可，避免一次慢查询永久占用来源。
                    await ReleaseHostAsync(host, token, null, null, null);
                    throw SourceFailure.Defer("主机请求许可确认超时");
                }
                return token;
            }
            var blocked = await ExecuteAsync(db => db.QueryToListAsync(r => (Seconds: r.GetInt64(0), Reason: r.GetString(1)), """
                SELECT ceil(extract(epoch FROM cooldown_until-statement_timestamp()))::bigint,last_error
                FROM sys_host_cooldown WHERE host=@host AND cooldown_until>statement_timestamp()
                UNION ALL
                SELECT 0::bigint,'主机许可释放未确认，请在运行保障核对'
                FROM sys_host_cooldown WHERE host=@host AND lease_until<=statement_timestamp()
                  AND (cooldown_until IS NULL OR cooldown_until<=statement_timestamp())
                """, ct, new DataParameter("host", host)), ct);
            if (blocked.Count > 0)
            {
                var (seconds, reason) = blocked.Single();
                // 失联的请求可能已收到长时间限流，过期只能进入人工核对，不能重新占用。
                if (seconds == 0)
                {
                    throw SourceFailure.Defer(reason);
                }
                throw SourceFailure.Defer($"来源冷却中，剩余约 {seconds} 秒。上次失败原因：{reason}");
            }
            // 冷却和待核对优先于繁忙提示。超出交接窗口仅让行，不改动持有者的许可。
            if (System.Diagnostics.Stopwatch.GetElapsedTime(waiting) >= TimeSpan.FromMilliseconds(600))
            {
                throw SourceFailure.Defer("主机许可已占用，暂缓本轮访问");
            }
            await Task.Delay(200, ct);
        }
    }

    /// <summary>释放和发布冷却原子完成。收到限流后即便任务已取消，也要向其他节点传递等待期限。</summary>
    public async Task ReleaseHostAsync(string host, Guid token, string? error, TimeSpan? delay, DateTimeOffset? date)
    {
        // 独立于轮次取消做有界补记。每次用新连接重试原令牌，绝不重新发送 HTTP。
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                var released = await ExecuteAsync(db => db.ExecuteAsync<bool>("""
                    WITH applied AS (
                        UPDATE sys_host_cooldown SET lease_token=NULL,lease_until=NULL,
                            released_token=@token,last_error=@error::text,
                            cooldown_until=CASE WHEN @error::text IS NOT NULL THEN greatest(
                                clock_timestamp()+make_interval(secs=>greatest(60,@seconds)),@date::timestamptz) END
                        WHERE host=@host AND lease_token=@token RETURNING 1
                    )
                    SELECT EXISTS(SELECT FROM applied) OR EXISTS(
                        SELECT FROM sys_host_cooldown WHERE host=@host AND released_token=@token AND lease_token IS NULL)
                    """, timeout.Token, new DataParameter("host", host), new DataParameter("token", token),
                    new DataParameter("error", error), new DataParameter("seconds", delay?.TotalSeconds ?? 0),
                    new DataParameter("date", date?.ToString("O", System.Globalization.CultureInfo.InvariantCulture))), timeout.Token);
                if (released)
                {
                    return;
                }
                break;
            }
            catch (Exception ex) when (ex is KDbException or OperationCanceledException)
            {
                if (attempt >= 2)
                {
                    throw new KDbException("主机许可释放未确认", ex);
                }
                await Task.Delay(100 << attempt, CancellationToken.None);
            }
        }
        // 人工已处理或许可已换代，旧节点不可覆盖更晚的冷却。
        throw new KDbException("主机请求许可已失效", new InvalidOperationException("许可已变化"));
    }
}
