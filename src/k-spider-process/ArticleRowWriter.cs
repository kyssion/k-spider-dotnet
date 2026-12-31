using System.Collections.Frozen;
using LinqToDB.Data;
using Npgsql;

namespace KSpider.Process;

/// <summary>一批共用调用方的事务。只持有正在写入的详情元数据，便于重放退避定位输入版本。</summary>
internal sealed class ArticleRowWriter(DataConnection db, ArticleBatchKind kind)
{
    // 同花顺文章和快讯共用主机，必须按 SQL 匹配的解析器编码取用，不能按主机建索引。
    private static readonly FrozenDictionary<string, ArticleParser> Parsers =
        ArticleParser.All.ToFrozenDictionary(parser => parser.Code, StringComparer.Ordinal);

    // 等锁时间不应抵扣退避时长，用同一写入语句的时间作为结果时间和重试基准。
    private const string Save = """
        INSERT INTO processed_article
            (detail_id,input_update_time,parser_code,parser_version,source_url,title,body,published_at,status,fail_count,next_retry_at,last_error,update_time)
        SELECT id,update_time,@code,@version,fetch_url,@title::text,@body::text,@published::timestamptz,
            CASE WHEN @count=0 THEN 'success' ELSE 'failed' END,@count,
            CASE WHEN @count>0 THEN statement_timestamp()+interval '1 minute'*least(60,power(2,least(6,@count-1))) END,
            CASE WHEN @count>0 THEN '标题或正文无效' END,statement_timestamp()
        FROM data_detail WHERE id=@id
        ON CONFLICT (detail_id) DO UPDATE SET
            input_update_time=excluded.input_update_time, parser_code=excluded.parser_code,
            parser_version=excluded.parser_version, source_url=excluded.source_url,
            title=excluded.title,body=excluded.body,published_at=excluded.published_at,status=excluded.status,fail_count=excluded.fail_count,
            next_retry_at=excluded.next_retry_at,last_error=excluded.last_error,update_time=excluded.update_time
        """;

    // 每条增量仍有独立保存点。将相邻语句同送，成功路径减少两次往返。
    // 清理和释放必须在文章拒写的捕获范围之外，任一失败仍回滚整批。
    private const string SaveIncremental = "SAVEPOINT article_write;\n" + Save;
    private const string ClearFault = "DELETE FROM sys_article_fault WHERE detail_id=@id";
    private const string FinishIncremental = ClearFault + "; RELEASE SAVEPOINT article_write";

    // 详情行已经 FOR UPDATE。新版本先移除旧记录，保证旧的人工恢复请求不能作用于新故障。
    private const string Isolate = """
        DELETE FROM sys_article_fault f USING data_detail d
        WHERE f.detail_id=@id AND d.id=f.detail_id
          AND (f.input_time<>d.update_time OR f.parser_code<>@code OR f.parser_version<>@version);
        INSERT INTO sys_article_fault AS f(detail_id,input_time,parser_code,parser_version,attempts,last_error,next_attempt_at)
        SELECT id,update_time,@code,@version,1,@error,clock_timestamp()+interval '5 seconds' FROM data_detail WHERE id=@id
        ON CONFLICT(detail_id) DO UPDATE SET
          attempts=f.attempts+1,last_error=@error,update_time=clock_timestamp(),
          next_attempt_at=CASE WHEN f.attempts<4 THEN clock_timestamp()+interval '5 seconds'*power(2,f.attempts) END
        """;

    /// <summary>读原文、解析和批末推进都不属于拒写位置。结果写入或清理抛错时保留本行供调用方登记。</summary>
    internal ArticleQueue.Input? Writing { get; private set; }

    /// <summary>跳过的行不读取大字段。清理成功或已登记隔离后，才向批次返回一个最终结果。</summary>
    internal async Task<ArticleRowResult> WriteAsync(ArticleQueue.Input row, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (row.Code is null)
        {
            return new(ArticleRowStatus.Skipped);
        }

        var parser = Parsers[row.Code];
        var id = new DataParameter("id", row.Id);
        var raw = await db.ExecuteAsync<byte[]>("SELECT raw FROM data_detail WHERE id=@id", ct, id);
        var article = parser.Parse(raw, row.Address);
        var incremental = kind == ArticleBatchKind.Incremental;
        Writing = row;
        try
        {
            await db.ExecuteAsync(incremental ? SaveIncremental : Save, ct, id, new DataParameter("code", parser.Code),
                new DataParameter("version", parser.Version), new DataParameter("title", article?.Title),
                new DataParameter("published", article?.PublishedAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
                new DataParameter("body", article?.Body), new DataParameter("count", article is null ? row.Failures + 1 : 0));
        }
        catch (PostgresException ex) when (incremental && !ct.IsCancellationRequested &&
            (ex.SqlState[..2] is "22" or "23" || ex.SqlState == "P0001"))
        {
            // 只隔离结果写入明确拒绝的单行。即使写的是解析失败记录，同一条也不能再记一次内容失败。
            await IsolateAsync(id, parser, ex, ct);
            Writing = null;
            return new(ArticleRowStatus.Isolated, ex);
        }

        // 清理和释放失败必须回滚整批，不能被上面的文章拒写分支捕获。
        if (kind != ArticleBatchKind.Standalone)
        {
            await db.ExecuteAsync(incremental ? FinishIncremental : ClearFault, ct, id);
        }
        Writing = null;
        return new(article is null ? ArticleRowStatus.Failed : ArticleRowStatus.Succeeded);
    }

    /// <summary>回滚单行后再写隔离版本。恢复或登记失败须保留两侧异常，交给外层回滚。</summary>
    private Task IsolateAsync(DataParameter id, ArticleParser parser, PostgresException error, CancellationToken ct) =>
        db.RestoreAndRecordAsync("ROLLBACK TO SAVEPOINT article_write", error, async () =>
        {
            await db.ExecuteAsync(Isolate, ct, id, new DataParameter("code", parser.Code),
                new DataParameter("version", parser.Version), new DataParameter("error", $"增量存储失败（{error.SqlState}）"));
            await db.ExecuteAsync("RELEASE SAVEPOINT article_write", ct);
        }, ct);
}
