using System.Globalization;
using KSpider.Admin.Repository.Models;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>仅维护巡检样本和历史时间轴。按需读取实时快照不触发落盘或过期清理。</summary>
internal sealed class PostgresMonitorHistory(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    /// <summary>只写汇总。清理和插入原子执行，重复巡检保留同一时段首份样本。</summary>
    internal Task SampleAsync(OperationsView view, CancellationToken ct) =>
        ExecuteAsync(db => db.ExecuteAsync("""
            WITH expired AS (
                DELETE FROM sys_monitor_sample WHERE sampled_at < statement_timestamp() - interval '168 hours'
            )
            INSERT INTO sys_monitor_sample(bucket,sampled_at,alerts,online_nodes,running_tasks,pending,failed_articles,queued_jobs)
            VALUES (date_bin(interval '5 minutes',@sample::timestamptz,timestamptz 'epoch'),@sample::timestamptz,
                    @alerts,@online,@running,@pending::bigint,@failed,@queued)
            ON CONFLICT (bucket) DO NOTHING
            """, ct, // 显式携带 UTC 偏移，避免驱动按会话时区解释无时区参数。
            Parameter("sample", view.SampledAt.ToString("O", CultureInfo.InvariantCulture)), Parameter("alerts", view.Alerts.Count),
            Parameter("online", view.OnlineNodes), Parameter("running", view.RunningTasks), Parameter("pending", view.Pending),
            Parameter("failed", view.FailedArticles), Parameter("queued", view.QueuedJobs)), ct);

    /// <summary>先生成固定长度的时间轴，再按主键倒序取每段末样本，空段保留空值。</summary>
    internal Task<List<MonitorPoint>> TrendsAsync(bool weekly, CancellationToken ct) =>
        ExecuteAsync(db => db.QueryToListAsync(r => new MonitorPoint(GetDateTime(r, 0),
            r.IsDBNull(1) ? null : GetDateTime(r, 1), GetNullableInt32(r, 2), GetNullableInt32(r, 3),
            r.IsDBNull(4) ? null : r.GetInt64(4), r.IsDBNull(5) ? null : r.GetInt64(5),
            r.IsDBNull(6) ? null : r.GetInt64(6), r.IsDBNull(7) ? null : r.GetInt64(7)), """
            WITH period AS (SELECT make_interval(mins=>@minutes) AS step),
            timeline AS (
                SELECT date_bin(step,statement_timestamp(),timestamptz 'epoch') - n * step AS start_at,step
                FROM period CROSS JOIN generate_series(0,@count-1) AS n
            )
            SELECT t.start_at,s.sampled_at,s.alerts,s.online_nodes,s.running_tasks,s.pending,s.failed_articles,s.queued_jobs
            FROM timeline t LEFT JOIN LATERAL (
                SELECT * FROM sys_monitor_sample
                WHERE bucket>=t.start_at AND bucket<t.start_at+t.step AND sampled_at<=statement_timestamp()
                ORDER BY bucket DESC LIMIT 1
            ) s ON true ORDER BY t.start_at
            """, ct, Parameter("minutes", weekly ? 60 : 5), Parameter("count", weekly ? 168 : 288)), ct);
}
