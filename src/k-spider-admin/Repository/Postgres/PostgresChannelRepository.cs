using System.Data.Common;
using System.Text;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>
///     channel / channel_category 数据访问；调度只读取 active 渠道。
/// </summary>
internal sealed partial class PostgresChannelRepository(IAdminDbConnectionFactory connectionFactory)
    : PostgresRepositoryBase(connectionFactory), IChannelRepository
{
    private const string ChannelColumns =
        "id, category_id, channel_name, source_adapter, detail_adapter, write_mode, retention_days, schedule::text AS schedule, status, extra::text AS extra, create_time, update_time";


    // 每组能力只带回最早的一项。过期但尚未核对的许可仍有令牌，不能让该主机影响选点。
    private static readonly string Waiting = $"""
        (SELECT jsonb_agg(jsonb_build_array(w.adapter,w.detail_adapter,w.host) ORDER BY w.queued,w.id)::text
         FROM (
            SELECT DISTINCT ON (s.adapter,s.detail_adapter,h.host)
                s.adapter,s.detail_adapter,h.host,{DetailInputs.QueueTime} AS queued,s.id
            FROM data_source s
            CROSS JOIN LATERAL (SELECT coalesce(lower(nullif(s.extra->>'wait_host','')),{DetailInputs.TargetHost}) AS host) h
            WHERE s.channel_id=channel.id AND s.extra ? 'wait_host' AND {DetailInputs.Eligible("statement_timestamp()")}
              AND NOT EXISTS (SELECT 1 FROM sys_host_cooldown c WHERE c.host=h.host
                  AND (c.lease_token IS NOT NULL OR c.cooldown_until>statement_timestamp()))
            ORDER BY s.adapter,s.detail_adapter,h.host,queued,s.id
         ) w)
        """;

    public Task<IReadOnlyList<ChannelRecord>> ListActiveForSchedulingAsync(CancellationToken cancellationToken)
    {
        var sql = $"""
            SELECT {ChannelColumns},{Waiting}
            FROM channel
            WHERE status='active'
            ORDER BY id
            """;

        return ExecuteAsync(
            async db => (IReadOnlyList<ChannelRecord>)await db.QueryToListAsync(
                ReadChannel,
                sql,
                cancellationToken),
            cancellationToken);
    }

    public Task<ChannelRecord?> GetAsync(long id, CancellationToken cancellationToken)
    {
        var sql = $"SELECT {ChannelColumns},{Waiting} FROM channel WHERE id=@id::bigint";
        return ExecuteAsync(async db =>
        {
            var rows = await db.QueryToListAsync(
                ReadChannel,
                sql,
                cancellationToken,
                Parameter("id", id));
            return rows.Count > 0 ? rows[0] : null;
        }, cancellationToken);
    }

    public Task<PageResult<ChannelRecord>> QueryAsync(ChannelQuery query, CancellationToken cancellationToken)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var where = new StringBuilder("WHERE 1=1");
        var parameters = new List<DataParameter>();

        if (query.CategoryId is { } categoryId)
        {
            where.Append(" AND category_id=@categoryId::bigint");
            parameters.Add(Parameter("categoryId", categoryId));
        }

        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            where.Append(" AND status=@status::text");
            parameters.Add(Parameter("status", query.Status));
        }

        var countSql = $"SELECT count(*)::bigint FROM channel {where}";
        var listSql = $"""
            SELECT {ChannelColumns}
            FROM channel
            {where}
            ORDER BY id
            LIMIT @limit::int OFFSET @offset::int
            """;

        return ExecuteAsync(async db =>
        {
            var total = await db.ExecuteAsync<long>(countSql, cancellationToken, parameters.ToArray());
            var listParameters = new List<DataParameter>(parameters)
            {
                Parameter("limit", pageSize),
                Parameter("offset", (page - 1) * pageSize),
            };
            var items = await db.QueryToListAsync(
                ReadChannel,
                listSql,
                cancellationToken,
                listParameters.ToArray());
            return new PageResult<ChannelRecord>(items, page, pageSize, total);
        }, cancellationToken);
    }

    public Task<IReadOnlyList<ChannelCategoryRecord>> ListCategoriesAsync(CancellationToken cancellationToken)
    {
        const string sql = """
            SELECT id, parent_id, name, path, sort_no, status
            FROM channel_category
            ORDER BY path
            """;

        return ExecuteAsync(
            async db => (IReadOnlyList<ChannelCategoryRecord>)await db.QueryToListAsync(
                reader => new ChannelCategoryRecord(
                    reader.GetInt64(0),
                    reader.IsDBNull(1) ? null : reader.GetInt64(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetInt32(4),
                    reader.GetString(5)),
                sql,
                cancellationToken),
            cancellationToken);
    }

    public Task<bool> UpdateStatusAsync(long id, string status, CancellationToken cancellationToken)
    {
        const string sql = """
            UPDATE channel
            SET status=@status::text, update_time=greatest(clock_timestamp(),update_time+interval '1 microsecond')
            WHERE id=@id::bigint AND status <> 'retired'
            """;

        return ExecuteAsync(
            async db => await db.ExecuteAsync(
                sql,
                cancellationToken,
                Parameter("id", id),
                Parameter("status", status)) > 0,
            cancellationToken);
    }

    private static ChannelRecord ReadChannel(DbDataReader reader)
    {
        return new ChannelRecord(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            GetNullableInt32(reader, 6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            GetDateTime(reader, 10),
            GetDateTime(reader, 11))
        {
            Waiting = reader.FieldCount > 12 && !reader.IsDBNull(12)
                ? System.Text.Json.JsonSerializer.Deserialize<string[][]>(reader.GetString(12)) ?? [] : [],
        };
    }
}
