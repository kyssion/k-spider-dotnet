using System.Data.Common;
using KSpider.Admin.Repository.Models;
using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>控制台只查询文本结果并登记重放，文章写入仍由独立进程负责。</summary>
internal sealed class PostgresArticleRepository(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    private const string Columns = """
        a.id,a.detail_id,d.source_id,d.channel_id,c.channel_name,a.title,a.source_url,a.status,
        a.fail_count,a.last_error,a.next_retry_at,a.update_time
        """;

    private const string Tables = """
        FROM processed_article a JOIN data_detail d ON d.id=a.detail_id JOIN channel c ON c.id=d.channel_id
        """;

    internal Task<PageResult<ArticleView>> ListAsync(int page, int size, long? channel, string? status, string? text,
        CancellationToken ct) => ExecuteAsync(async db =>
    {
        // strpos 保留百分号和下划线的字面含义，关键词不能改变 SQL 或意外匹配全部记录。
        const string filter = Tables + " " + """
            WHERE (@channel::bigint IS NULL OR d.channel_id=@channel)
              AND (@status::text IS NULL OR a.status=@status)
              AND (@keyword::text IS NULL OR strpos(lower(a.title),lower(@keyword))>0
                  OR strpos(lower(a.body),lower(@keyword))>0)
            """;
        DataParameter[] Filters() => [Parameter("channel", channel), Parameter("status", status), Parameter("keyword", text)];
        var total = await db.ExecuteAsync<long>("SELECT count(*) " + filter, ct, Filters());
        var items = await db.QueryToListAsync(Read, "SELECT " + Columns + ", NULL::text " + filter +
            " ORDER BY a.update_time DESC,a.id DESC LIMIT @size OFFSET @skip", ct,
            [.. Filters(), Parameter("size", size), Parameter("skip", (page - 1L) * size)]);
        return new PageResult<ArticleView>(items, page, size, total);
    }, ct);

    internal Task<ArticleView?> GetAsync(long id, CancellationToken ct) =>
        ExecuteAsync(async db => (await db.QueryToListAsync(Read,
            "SELECT " + Columns + ",a.body " + Tables + " WHERE a.id=@id", ct, Parameter("id", id))).SingleOrDefault(), ct);

    internal Task<long> EnqueueAsync(long fromId, long toId, CancellationToken ct) =>
        ExecuteAsync(async db => await db.ExecuteAsync<long>("""
            INSERT INTO sys_article_job(kind,status,from_id,to_id) VALUES ('replay','queued',@start,@finish)
            RETURNING id
            """, ct, Parameter("start", fromId), Parameter("finish", toId)), ct);

    internal Task<List<ArticleJobView>> JobsAsync(CancellationToken ct) => ExecuteAsync(db =>
        db.QueryToListAsync(r => new ArticleJobView(r.GetInt64(0), r.GetString(1), r.GetString(2),
            r.IsDBNull(3) ? null : r.GetInt64(3), r.IsDBNull(4) ? null : r.GetInt64(4), r.GetInt64(5),
            r.GetInt64(6), r.GetInt64(7), GetDateTime(r, 8)), """
            SELECT id,kind,status,from_id,to_id,last_id,succeeded,failed,update_time
            FROM sys_article_job ORDER BY (status='queued') DESC, update_time DESC,id DESC LIMIT 100
            """, ct), ct);

    private static ArticleView Read(DbDataReader r) => new(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3),
        r.GetString(4), GetNullableString(r, 5), r.GetString(6), r.GetString(7), r.GetInt32(8),
        GetNullableString(r, 9), r.IsDBNull(10) ? null : GetDateTime(r, 10), GetDateTime(r, 11), GetNullableString(r, 12));
}
