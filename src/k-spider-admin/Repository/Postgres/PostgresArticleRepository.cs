using System.Data.Common;
using KSpider.Admin.Repository.Models;
using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>控制台只查询文本结果并登记重放，文章写入仍由独立进程负责。</summary>
internal sealed class PostgresArticleRepository(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    private static readonly string Columns = $"""
        a.id,a.detail_id,d.source_id,d.channel_id,c.channel_name,a.title,a.source_url,a.status,
        a.fail_count,a.last_error,a.next_retry_at,a.update_time,
        CASE WHEN p.code IS NULL THEN 'unsupported' WHEN {ArticleInputs.Current} THEN 'current'
            ELSE 'pending' END
        """;

    private static readonly string Tables = $"""
        FROM processed_article a JOIN data_detail d ON d.id=a.detail_id JOIN channel c ON c.id=d.channel_id
        {ArticleInputs.Join}
        """;

    // 只合并同一仓储实例中尚未开始的相同查询，不跨连接配置或已取得的数据库快照复用结果。
    private readonly ArticleSearchQueue _searches = new();

    internal Task<PageResult<ArticleView>> ListAsync(int page, int size, long? channel, string? status, string? text,
        DateTimeOffset? publishedFrom, DateTimeOffset? publishedTo, CancellationToken ct) => text is null
        ? ReadPageAsync(page, size, channel, status, null, publishedFrom, publishedTo, ct)
        : _searches.ReadAsync(new(page, size, channel, status, text, publishedFrom, publishedTo),
            token => ReadPageAsync(page, size, channel, status, text, publishedFrom, publishedTo, token), ct);

    private Task<PageResult<ArticleView>> ReadPageAsync(int page, int size, long? channel, string? status, string? text,
        DateTimeOffset? publishedFrom, DateTimeOffset? publishedTo, CancellationToken ct) => ExecuteAsync(async db =>
    {
        // 先转义转义符自身，再转义两个通配符。大小写折叠沿用库的区域设置，匹配按字面进行。
        // LIKE 允许 PostgreSQL 对稀疏命中估算选择率，并在大表上采用并行扫描。
        var pattern = text is null ? null : "%" + text.Replace("!", "!!", StringComparison.Ordinal)
            .Replace("%", "!%", StringComparison.Ordinal).Replace("_", "!_", StringComparison.Ordinal) + "%";
        // 详情外键非空且强制引用完整，无渠道筛选时仅在取得当页主键后读取详情。
        var channelFilter = channel is null ? "" : "AND EXISTS (SELECT FROM data_detail d WHERE d.id=a.detail_id AND d.channel_id=@channel)";
        // 关键词只匹配一次，物化窄键供总数与翻页共享。无关键词允许优化器直接使用排序索引。
        // 先取本页主键再关联解析器与渠道名，越界页仍从同一快照取得精确总数。
        var matching = text is null ? "NOT MATERIALIZED" : "MATERIALIZED";
        // 基本汉字不参与大小写映射。仅为无法提取内部三元组的纯汉字短词省去整篇折叠。
        // 分字段排除过短的值，同时给计划器独立的选择率条件。比较原词字节，不能算入两端通配符。
        // 折叠可能改变字节数，混排、转义符及更长的词保留原表达式和数据库的区域规则。
        var predicate = text is { Length: 1 or 2 } && text.All(c => c is >= '\u4e00' and <= '\u9fff')
            ? """
              (octet_length(a.title)>=octet_length(@term) AND a.title COLLATE "C" LIKE @keyword)
                  OR (octet_length(a.body)>=octet_length(@term) AND a.body COLLATE "C" LIKE @keyword)
              """
            : """
              @keyword::text IS NULL OR lower(a.title) COLLATE "C" LIKE lower(@keyword) ESCAPE '!'
                  OR lower(a.body) COLLATE "C" LIKE lower(@keyword) ESCAPE '!'
              """;
        // 先取本页编号，再按原查询的区域规则定位首个字面命中。截取原字符串，不向客户端发整篇正文或 HTML。
        var context = text is null ? "NULL::text" : """
            CASE WHEN strpos(lower(a.title),lower(@term))>0 THEN
              substring(a.title FROM strpos(lower(a.title),lower(@term))-40 FOR char_length(@term)+80)
            ELSE substring(a.body FROM strpos(lower(a.body),lower(@term))-40 FOR char_length(@term)+80) END
            """;
        // 两端绑定为 UTC 时间，避免逐行解析日期文本。由数据库计算排他上界，允许末日为 9999-12-31。
        var sql = $"""
            WITH matches AS {matching} (
                SELECT a.id,a.update_time FROM processed_article a
                WHERE (@status::text IS NULL OR a.status=@status) {channelFilter}
                  AND (@first::timestamptz IS NULL OR a.published_at>=@first::timestamptz)
                  AND (@last::timestamptz IS NULL OR a.published_at<@last::timestamptz+interval '24 hours')
                  AND ({predicate})
            ), ids AS (SELECT id FROM matches ORDER BY update_time DESC,id DESC LIMIT @size OFFSET @skip)
            SELECT page.*,totals.total FROM (SELECT count(*) AS total FROM matches) totals
            LEFT JOIN (SELECT {Columns}, NULL::text,a.published_at,{context} {Tables} JOIN ids ON ids.id=a.id) page ON true
            ORDER BY page.update_time DESC,page.id DESC
            """;
        var rows = await db.QueryToListAsync(r => (Item: r.IsDBNull(0) ? null : Read(r), Total: r.GetInt64(16)),
            sql, ct, [.. ArticleInputs.Parameters(), Parameter("channel", channel), Parameter("status", status),
                Parameter("first", publishedFrom), Parameter("last", publishedTo), Parameter("term", text),
                Parameter("keyword", pattern), Parameter("size", size), Parameter("skip", (page - 1L) * size)]);
        return new PageResult<ArticleView>(rows.Select(r => r.Item).OfType<ArticleView>().ToList(), page, size, rows[0].Total);
    }, ct);

    internal Task<ArticleView?> GetAsync(long id, CancellationToken ct) =>
        ExecuteAsync(async db => (await db.QueryToListAsync(Read,
            "SELECT " + Columns + ",a.body,a.published_at,NULL::text " + Tables + " WHERE a.id=@id", ct, [.. ArticleInputs.Parameters(), Parameter("id", id)])).SingleOrDefault(), ct);

    /// <summary>并发重试在唯一索引上串行化。只回写相同键，不改变进度或更新时间，区间冲突不返回行。</summary>
    internal Task<long?> EnqueueAsync(long fromId, long toId, Guid? requestId, CancellationToken ct) =>
        ExecuteAsync(async db => await db.ExecuteAsync<long?>("""
            INSERT INTO sys_article_job AS j(kind,status,from_id,to_id,request_id)
            VALUES ('replay','queued',@start,@finish,@request::uuid)
            ON CONFLICT (request_id) DO UPDATE SET request_id=excluded.request_id
            WHERE j.kind='replay' AND j.from_id=excluded.from_id AND j.to_id=excluded.to_id
            RETURNING j.id
            """, ct, Parameter("start", fromId), Parameter("finish", toId), Parameter("request", requestId)), ct);

    private const string Jobs = """
        SELECT id,kind,status,from_id,to_id,last_id,succeeded,failed,update_time,create_time,
            skipped,storage_failures,last_error,next_attempt_at,storage_detail_id,last_progress_at FROM sys_article_job
        """;

    private static ArticleJobView ReadJob(DbDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2),
        r.IsDBNull(3) ? null : r.GetInt64(3), r.IsDBNull(4) ? null : r.GetInt64(4), r.GetInt64(5),
        r.GetInt64(6), r.GetInt64(7), GetDateTime(r, 8), GetDateTime(r, 9), r.IsDBNull(10) ? null : r.GetInt64(10),
        r.GetInt32(11), GetNullableString(r, 12), r.IsDBNull(13) ? null : GetDateTime(r, 13), r.IsDBNull(14) ? null : r.GetInt64(14),
        r.IsDBNull(15) ? null : GetDateTime(r, 15));

    /// <summary>兼容原有数组调用，控制台按编号跟踪使用独立的分页查询。</summary>
    internal Task<List<ArticleJobView>> JobsAsync(CancellationToken ct) => ExecuteAsync(db =>
        db.QueryToListAsync(ReadJob, Jobs + " ORDER BY (status='queued') DESC,update_time DESC,id DESC LIMIT 100", ct), ct);

    /// <summary>先在所有保留记录中筛选，再按不可变编号排序，避免游标推进引起跨页移动。</summary>
    internal Task<PageResult<ArticleJobView>> HistoryAsync(int page, int size, long? id, string? kind, string? status,
        CancellationToken ct) => ExecuteAsync(async db =>
    {
        const string where = """
            WHERE (@id::bigint IS NULL OR id=@id) AND (@kind::text IS NULL OR kind=@kind)
                AND (@status::text IS NULL OR status=@status)
            """;
        DataParameter[] Filters() => [Parameter("id", id), Parameter("kind", kind), Parameter("status", status)];
        var total = await db.ExecuteAsync<long>("SELECT count(*) FROM sys_article_job " + where, ct, Filters());
        var items = await db.QueryToListAsync(ReadJob, Jobs + " " + where + " ORDER BY id DESC LIMIT @size OFFSET @skip",
            ct, [.. Filters(), Parameter("size", size), Parameter("skip", (page - 1L) * size)]);
        return new PageResult<ArticleJobView>(items, page, size, total);
    }, ct);

    /// <summary>只复位暂停状态，保留已提交的区间、游标和计数。并发恢复只有一个请求成功。</summary>
    internal Task<int> ResumeAsync(long id, CancellationToken ct) => ExecuteAsync(async db =>
        await db.ExecuteAsync<int>("""
            WITH resumed AS (
                UPDATE sys_article_job SET status='queued',storage_failures=0,last_error=NULL,storage_detail_id=NULL,storage_input_time=NULL,
                    next_attempt_at=NULL,resumed_at=clock_timestamp(),update_time=clock_timestamp()
                WHERE id=@id AND kind='replay' AND status='paused' RETURNING id
            )
            SELECT CASE WHEN EXISTS(SELECT FROM resumed) THEN 1
                WHEN EXISTS(SELECT FROM sys_article_job WHERE id=@id) THEN 0 ELSE -1 END
            """, ct, Parameter("id", id)), ct);

    internal static readonly string CurrentFaults = $"""
        FROM sys_article_fault f JOIN data_detail d ON d.id=f.detail_id
        LEFT JOIN processed_article a ON a.detail_id=d.id
        {ArticleInputs.Join}
        WHERE {ArticleInputs.ActiveFault}
        """;

    internal Task<List<ArticleFaultView>> FaultsAsync(long after, CancellationToken ct) => ExecuteAsync(db =>
        db.QueryToListAsync(r => new ArticleFaultView(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt32(3),
            r.GetString(4), r.IsDBNull(5) ? null : GetDateTime(r, 5), GetDateTime(r, 6)),
            "SELECT f.id,d.id,d.channel_id,f.attempts,f.last_error,f.next_attempt_at,f.input_time " + CurrentFaults +
            " AND f.id>@after ORDER BY f.id LIMIT 100", ct, [.. ArticleInputs.Parameters(), Parameter("after", after)]), ct);

    // 与周期加工保持详情、隔离记录的取锁顺序。移除暂停标记只允许下一轮重试，不改文章。
    internal Task<int> ResumeFaultAsync(long id, CancellationToken ct) => ExecuteAsync(db => db.ExecuteAsync(
        "DELETE FROM sys_article_fault WHERE id IN (SELECT f.id " + CurrentFaults +
        " AND f.id=@id AND f.next_attempt_at IS NULL FOR UPDATE OF d,f)", ct,
        [.. ArticleInputs.Parameters(), Parameter("id", id)]), ct);

    private static ArticleView Read(DbDataReader r) => new(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3),
        r.GetString(4), GetNullableString(r, 5), r.GetString(6), r.GetString(7), r.GetInt32(8),
        GetNullableString(r, 9), r.IsDBNull(10) ? null : GetDateTime(r, 10), GetDateTime(r, 11), GetNullableString(r, 13), r.GetString(12),
        r.IsDBNull(14) ? null : GetDateTime(r, 14), GetNullableString(r, 15));
}
