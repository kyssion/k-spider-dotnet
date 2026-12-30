using System.Data;
using KSpider.Admin.Repository.Models;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>读取当前运行快照和按需文章质量。聚合查询在库内完成，查询次数不随渠道数量增长。</summary>
internal sealed partial class PostgresOperationsRepository(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    /// <summary>同一连接顺序读取三次，各语句可见其开始前的新提交。后两次观察不能替换聚合的采样时间。</summary>
    internal Task<OperationsMetrics> ReadAsync(int failureThreshold, int staleHours, int inactivitySeconds, bool preview,
        CancellationToken ct) => ExecuteAsync(async db =>
    {
        var metrics = await ReadMetricsAsync(db, failureThreshold, staleHours, inactivitySeconds, preview, ct);
        var (invalid, conflicts) = await ReadTaskIssuesAsync(db, ct);
        var waits = await PostgresOperationsRecovery.ReadHostWaitsAsync(db, ct);
        return metrics with { InvalidTasks = invalid, Conflicts = conflicts, HostWaits = waits };
    }, ct);

    /// <summary>异常快照与同渠道冲突共用一次读取，不能将两次观察到的任务代次混在一起。</summary>
    private static async Task<(long[] Invalid, (long Channel, long[] Ids)[] Conflicts)> ReadTaskIssuesAsync(
        DataConnection db, CancellationToken ct)
    {
        // 非终态快照与对账使用相同的校验路径，损坏任务仍可按编号人工取消。
        var active = await db.QueryToListAsync(r => (Id: r.GetInt64(0), Detail: r.GetString(1), Extra: r.GetString(2),
            Node: r.GetGuid(3), Type: r.GetString(4)), $"""
            SELECT id,task_detail::text,extra::text,node_id,task_type FROM sys_task
            WHERE status IN ({TaskStatusSql.NonTerminal}) ORDER BY id
            """, ct);
        var invalid = active.Where(t => Tasks.TaskDetail.ReadForDispatch(t.Detail) is null ||
            Tasks.TaskDetail.ReadDispatchIdentity(t.Extra) is null || t.Node == Guid.Empty ||
            t.Type != Tasks.TaskTypes.ChannelRound).Select(t => t.Id).ToArray();

        var conflicts = active.GroupBy(t => Tasks.TaskDetail.ChannelOf(t.Detail))
            .Where(g => g.Key > 0 && g.Count() > 1).Select(g => (g.Key, g.Select(t => t.Id).ToArray())).ToArray();
        return (invalid, conflicts);
    }

    /// <summary>首行读取全局指标，所有渠道使用同一采样时间。空渠道库只跳过左连接产生的空行。</summary>
    private static async Task<OperationsMetrics> ReadMetricsAsync(DataConnection db, int failureThreshold,
        int staleHours, int inactivitySeconds, bool preview, CancellationToken ct)
    {
        OperationsMetrics? summary = null;
        var channels = await db.QueryToListAsync(r =>
        {
            summary ??= ReadSummary(r);
            return r.IsDBNull("channel_id") ? null : ReadChannel(r, summary.Now, staleHours);
        }, OperationsMetricsSql.Query, ct, [.. ArticleInputs.Parameters(), Parameter("threshold", failureThreshold),
            Parameter("inactive", inactivitySeconds), Parameter("preview", preview)]);
        if (summary is null)
        {
            throw new InvalidOperationException("运行保障缺少汇总行");
        }
        return summary with { Channels = channels.OfType<ChannelHealth>().ToArray() };
    }

    /// <summary>资源与详情分别聚合，避免一对多放大计数。样例按最小详情号回查同一行，整条语句共用快照。</summary>
    internal Task<List<ChannelArticleQuality>> ArticleQualityAsync(CancellationToken ct) =>
        ExecuteAsync(db => db.QueryToListAsync(r => new ChannelArticleQuality(
            r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6),
            r.GetInt64(7), r.GetInt64(8), r.IsDBNull(9) ? null : r.GetInt64(9),
            r.IsDBNull(10) ? null : r.GetInt64(10), r.IsDBNull(11) ? null : r.GetInt64(11)), $$"""
            WITH sources AS (
                SELECT channel_id,count(*) AS total,count(*) FILTER (WHERE exec_status='failed') AS failed
                FROM data_source GROUP BY channel_id
            ), classified AS (
                SELECT d.channel_id,d.id,a.update_time-d.update_time AS elapsed,
                    CASE WHEN p.code IS NULL THEN 'unsupported'
                         WHEN {{ArticleInputs.Current}} IS NOT TRUE THEN 'waiting'
                         WHEN a.status='success' THEN 'readable' ELSE 'failed' END AS state
                FROM data_detail d
                LEFT JOIN processed_article a ON a.detail_id=d.id
                {{ArticleInputs.Join}}
                WHERE d.exec_status='success'
            ), counts AS (
                SELECT channel_id,count(*) AS total,
                    count(*) FILTER (WHERE state='readable') AS readable,
                    count(*) FILTER (WHERE state='failed') AS failed,
                    count(*) FILTER (WHERE state='waiting') AS waiting,
                    count(*) FILTER (WHERE state='unsupported') AS unsupported,
                    percentile_disc(0.95) WITHIN GROUP (ORDER BY (extract(epoch FROM elapsed)*1000)::bigint)
                        FILTER (WHERE state='readable' AND elapsed>=interval '0') AS p95,
                    min(id) FILTER (WHERE state<>'readable') AS sample
                FROM classified GROUP BY channel_id
            )
            SELECT c.id,c.channel_name,coalesce(s.total,0),coalesce(s.failed,0),coalesce(q.total,0),
                   coalesce(q.readable,0),coalesce(q.failed,0),coalesce(q.waiting,0),coalesce(q.unsupported,0),
                   q.p95,d.source_id,q.sample
            FROM channel c
            LEFT JOIN sources s ON s.channel_id=c.id
            LEFT JOIN counts q ON q.channel_id=c.id
            LEFT JOIN data_detail d ON d.id=q.sample
            ORDER BY c.id
            """, ct, ArticleInputs.Parameters()), ct);
}
