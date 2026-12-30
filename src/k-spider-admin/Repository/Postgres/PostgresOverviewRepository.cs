using System.Data.Common;
using System.Globalization;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>
///     总览统计查询；多个聚合在同一连接内执行，结果是近似快照。
/// </summary>
internal sealed class PostgresOverviewRepository(IAdminDbConnectionFactory connectionFactory)
    : PostgresRepositoryBase(connectionFactory), IOverviewRepository
{
    private static readonly string RecentFailuresSql = $"""
        SELECT id,
               task_detail->>'channel_id' AS channel_id,
               node_id,
               status,
               extra->>'fail_count' AS fail_count,
               left(extra->>'last_error', 500) AS last_error,
               update_time
        FROM sys_task
        WHERE status IN ({TaskStatusSql.ReportedFailures})
        ORDER BY update_time DESC, id DESC
        LIMIT 10
        """;

    public Task<OverviewSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        return ExecuteAsync(async db =>
        {
            var channelCounts = await QueryCountsAsync(db, "channel", cancellationToken);
            var taskCounts = await QueryCountsAsync(db, "sys_task", cancellationToken);
            var nodeCounts = await QueryCountsAsync(db, "sys_node", cancellationToken);
            var recentFailures = await db.QueryToListAsync(
                ReadRecentFailure,
                RecentFailuresSql,
                cancellationToken);

            return BuildSnapshot(channelCounts, taskCounts, nodeCounts, recentFailures);
        }, cancellationToken);
    }

    private static Task<List<StatusCount>> QueryCountsAsync(
        DataConnection db,
        string table,
        CancellationToken cancellationToken)
    {
        var sql = $"SELECT status, count(*)::bigint FROM {table} GROUP BY status";
        return db.QueryToListAsync(
            reader => new StatusCount(reader.GetString(0), reader.GetInt64(1)),
            sql,
            cancellationToken);
    }

    private static OverviewSnapshot BuildSnapshot(
        IReadOnlyList<StatusCount> channelCounts,
        IReadOnlyList<StatusCount> taskCounts,
        IReadOnlyList<StatusCount> nodeCounts,
        IReadOnlyList<RecentTaskFailure> recentFailures)
    {
        var channels = new ChannelStatusCounts(
            channelCounts.Sum(item => item.Count),
            Count(channelCounts, "active"),
            Count(channelCounts, "paused"),
            Count(channelCounts, "retired"));

        var nodes = new NodeStatusCounts(
            nodeCounts.Sum(item => item.Count),
            Count(nodeCounts, "online"),
            Count(nodeCounts, "offline"));

        var byStatus = taskCounts.ToDictionary(
            item => item.Status,
            item => item.Count,
            StringComparer.Ordinal);

        return new OverviewSnapshot(
            channels,
            taskCounts.Sum(item => item.Count),
            byStatus,
            nodes,
            recentFailures);
    }

    private static long Count(IReadOnlyList<StatusCount> counts, string status)
    {
        return counts
            .Where(item => string.Equals(item.Status, status, StringComparison.Ordinal))
            .Sum(item => item.Count);
    }

    private static RecentTaskFailure ReadRecentFailure(DbDataReader reader)
    {
        // 只对最近十行做容错转换，坏元数据沿用缺失时的零值，避免排障页面也随之失效。
        long.TryParse(GetNullableString(reader, 1), NumberStyles.None, CultureInfo.InvariantCulture, out var channelId);
        int.TryParse(GetNullableString(reader, 4), NumberStyles.None, CultureInfo.InvariantCulture, out var failCount);
        return new RecentTaskFailure(
            reader.GetInt64(0),
            channelId,
            reader.GetGuid(2),
            reader.GetString(3),
            failCount,
            GetNullableString(reader, 5),
            GetDateTime(reader, 6));
    }

    private sealed record StatusCount(string Status, long Count);
}
