using KSpider.Crawler.Kernel;
using LinqToDB.Data;

namespace KSpider.Crawler.Repository;

internal sealed partial class RoundRepository
{
    /// <summary>按数据库时间抢占单次许可。并发请求等待当前持有者公布响应，冷却中的重试不更新期限。</summary>
    internal async Task<Guid> AcquireHostAsync(string host, CancellationToken ct)
    {
        const string claim = """
            INSERT INTO sys_host_cooldown AS h(host,lease_token,lease_until)
            VALUES (@host,@token,clock_timestamp()+interval '60 seconds')
            ON CONFLICT (host) DO UPDATE SET lease_token=@token,lease_until=clock_timestamp()+interval '60 seconds',
                cooldown_until=NULL,last_error=NULL
            WHERE (h.lease_until IS NULL OR h.lease_until<=clock_timestamp())
              AND (h.cooldown_until IS NULL OR h.cooldown_until<=clock_timestamp())
            """;
        var token = Guid.NewGuid();
        while (true)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var acquired = await ExecuteAsync(db => db.ExecuteAsync(claim, ct,
                new DataParameter("host", host), new DataParameter("token", token)), ct);
            if (acquired == 1)
            {
                // 极慢的数据库往返可能耗尽许可，必须给最长 30 秒的 HTTP 请求留足时间。
                if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(25))
                {
                    throw SourceFailure.Defer("主机请求许可确认超时");
                }
                return token;
            }
            var blocked = await ExecuteAsync(db => db.QueryToListAsync(r => (Seconds: r.GetInt64(0), Reason: r.GetString(1)), """
                SELECT ceil(extract(epoch FROM cooldown_until-clock_timestamp()))::bigint,last_error
                FROM sys_host_cooldown WHERE host=@host AND cooldown_until>clock_timestamp()
                """, ct, new DataParameter("host", host)), ct);
            if (blocked.Count > 0)
            {
                var (seconds, reason) = blocked.Single();
                throw SourceFailure.Defer($"来源冷却中，剩余约 {seconds} 秒。上次失败原因：{reason}");
            }
            await Task.Delay(200, ct);
        }
    }

    /// <summary>释放和发布冷却原子完成。收到限流后即便任务已取消，也要向其他节点传递等待期限。</summary>
    internal Task ReleaseHostAsync(string host, Guid token, string? error, TimeSpan? delay, DateTimeOffset? date) =>
        ExecuteAsync(async db =>
        {
            var updated = await db.ExecuteAsync("""
                UPDATE sys_host_cooldown SET lease_token=NULL,lease_until=NULL,last_error=@error::text,
                  cooldown_until=CASE WHEN @error::text IS NOT NULL THEN greatest(
                    clock_timestamp()+make_interval(secs=>greatest(60,@seconds)),@date::timestamptz) END
                WHERE host=@host AND lease_token=@token
                """, CancellationToken.None, new DataParameter("host", host), new DataParameter("token", token),
                new DataParameter("error", error), new DataParameter("seconds", delay?.TotalSeconds ?? 0),
                new DataParameter("date", date?.ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
            return updated == 1 ? updated : throw new InvalidOperationException("主机请求许可已失效");
        }, CancellationToken.None);
}
