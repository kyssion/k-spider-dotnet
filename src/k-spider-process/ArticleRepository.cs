using LinqToDB;
using LinqToDB.Data;

namespace KSpider.Process;

/// <summary>存储故障中止整批，不能变成某篇文章的内容错误。</summary>
internal sealed class KDbException(Exception inner) : Exception("文章加工存储失败", inner);

/// <summary>逐条记录输入版本代替单一高水位。晚提交、锁冲突或取消均可在下一批重新发现。</summary>
internal sealed class ArticleRepository(string connection)
{
    private sealed record Input(long Id, string Code, int Failures);
    private readonly DataOptions _options = new DataOptions().UsePostgreSQL(connection);

    // 只锁定主键，逐条加载大字段，避免把整批原始载荷同时放进内存。
    private const string Candidates = """
        WITH parsers AS (
            SELECT * FROM unnest(@hosts::text[],@codes::text[],@versions::int[]) AS p(host,code,version)
        )
        SELECT d.id,p.code,CASE WHEN a.input_update_time=d.update_time AND a.parser_code=p.code
            AND a.parser_version=p.version THEN a.fail_count ELSE 0 END
        FROM data_detail d
        JOIN parsers p ON split_part(d.fetch_url,'/',3)=p.host
        LEFT JOIN processed_article a ON a.detail_id=d.id
        WHERE d.exec_status='success' AND d.adapter IN ('web.html.detail','stats.zxfb.detail')
          AND (CASE WHEN @start::bigint IS NOT NULL THEN d.id BETWEEN @start AND @finish::bigint
            ELSE a.id IS NULL OR a.input_update_time<>d.update_time OR a.parser_code<>p.code
              OR a.parser_version<>p.version OR a.next_retry_at<=now() END)
        """;
    private const string Select = Candidates + """

        ORDER BY CASE WHEN @start::bigint IS NULL THEN d.update_time END,d.id
        LIMIT @limit FOR UPDATE OF d
        """;

    private const string Save = """
        INSERT INTO processed_article
            (detail_id,input_update_time,parser_code,parser_version,source_url,title,body,status,fail_count,next_retry_at,last_error)
        SELECT id,update_time,@code,@version,fetch_url,@title::text,@body::text,
            CASE WHEN @count=0 THEN 'success' ELSE 'failed' END,@count,
            CASE WHEN @count>0 THEN now()+interval '1 minute'*least(60,power(2,least(6,@count-1))) END,
            CASE WHEN @count>0 THEN '标题或正文无效' END
        FROM data_detail WHERE id=@id
        ON CONFLICT (detail_id) DO UPDATE SET
            input_update_time=excluded.input_update_time, parser_code=excluded.parser_code,
            parser_version=excluded.parser_version, source_url=excluded.source_url,
            title=excluded.title,body=excluded.body,status=excluded.status,fail_count=excluded.fail_count,
            next_retry_at=excluded.next_retry_at,last_error=excluded.last_error,update_time=now()
        """;

    internal async Task<(int Succeeded, int Failed, long LastId)> RunAsync(BatchOptions batch, CancellationToken ct)
    {
        // 增量命令只处理一批。显式重放按主键翻页，避免较大区间被批量上限截断。
        var succeeded = 0;
        var failed = 0;
        var lastId = 0L;
        do
        {
            var result = await RunBatchAsync(batch, ct);
            succeeded += result.Succeeded;
            failed += result.Failed;
            if (result.LastId == 0)
            {
                break;
            }
            lastId = result.LastId;
            if (!batch.From.HasValue || lastId >= batch.To || result.Succeeded + result.Failed < batch.Limit)
            {
                break;
            }
            batch = batch with { From = lastId + 1 };
        } while (true);
        return (succeeded, failed, lastId);
    }

    // 周期内两种工作独立提交。没有重放也必须留下增量巡检记录。
    internal async Task RunCycleAsync(int limit, CancellationToken ct)
    {
        var batch = new BatchOptions(limit, null, null);
        try
        {
            await RunBatchAsync(batch, ct, queued: true);
        }
        catch (KDbException)
        {
            // 旧区间的约束冲突不能阻塞新文章。保留原异常让宿主记录重放失败。
            await RunBatchAsync(batch, ct, incremental: true);
            throw;
        }
        await RunBatchAsync(batch, ct, incremental: true);
    }

    private sealed record Replay(long Id, long From, long To, long Last);

    private async Task<(int Succeeded, int Failed, long LastId)> RunBatchAsync(BatchOptions batch,
        CancellationToken ct, bool queued = false, bool incremental = false)
    {
        try
        {
            await using var db = new DataConnection(_options);
            await using var transaction = await db.BeginTransactionAsync(ct);
            try
            {
                Replay? job = null;
                if (queued)
                {
                    // 队列行锁与详情写入共享事务，进程中断时无需回收租约。
                    job = (await db.QueryToListAsync(r => new Replay(r.GetInt64(0), r.GetInt64(1),
                        r.GetInt64(2), r.GetInt64(3)), """
                        SELECT id,from_id,to_id,last_id FROM sys_article_job
                        WHERE status='queued' ORDER BY update_time,id LIMIT 1 FOR UPDATE SKIP LOCKED
                        """, ct)).SingleOrDefault();
                    if (job is null)
                    {
                        await transaction.CommitAsync(ct);
                        return default;
                    }
                    batch = batch with { From = Math.Max(job.From, job.Last + 1), To = job.To };
                }
                var parsers = ArticleParser.All;
                DataParameter[] Parameters() =>
                [
                    new DataParameter("hosts", parsers.Select(p => p.Host).ToArray()),
                    new DataParameter("codes", parsers.Select(p => p.Code).ToArray()),
                    new DataParameter("versions", parsers.Select(p => p.Version).ToArray()),
                    new DataParameter("limit", batch.Limit), new DataParameter("start", batch.From),
                    new DataParameter("finish", batch.To),
                ];
                var rows = await db.QueryToListAsync(r => new Input(r.GetInt64(0), r.GetString(1), r.GetInt32(2)),
                    batch.From.HasValue ? Select : Select + " SKIP LOCKED", ct, Parameters());
                var failed = 0;
                foreach (var row in rows)
                {
                    ct.ThrowIfCancellationRequested();
                    var parser = parsers.Single(p => p.Code == row.Code);
                    var id = new DataParameter("id", row.Id);
                    var raw = await db.ExecuteAsync<byte[]>("SELECT raw FROM data_detail WHERE id=@id", ct, id);
                    var article = parser.Parse(raw);
                    if (article is null)
                    {
                        failed++;
                    }
                    await db.ExecuteAsync(Save, ct, id, new DataParameter("code", parser.Code),
                        new DataParameter("version", parser.Version), new DataParameter("title", article?.Title),
                        new DataParameter("body", article?.Body), new DataParameter("count", article is null ? row.Failures + 1 : 0));
                }
                var last = rows.LastOrDefault()?.Id ?? 0;
                if (job is not null)
                {
                    await db.ExecuteAsync("""
                        UPDATE sys_article_job SET last_id=greatest(last_id,@last), update_time=clock_timestamp(),
                            succeeded=succeeded+@ok, failed=failed+@failed,
                            status=CASE WHEN @done THEN 'completed' ELSE 'queued' END
                        WHERE id=@id
                        """, ct, new DataParameter("last", last), new DataParameter("ok", rows.Count - failed),
                        new DataParameter("failed", failed), new DataParameter("done", rows.Count < batch.Limit || last >= job.To),
                        new DataParameter("id", job.Id));
                }
                if (incremental)
                {
                    // 待办数与实际选取复用相同的来源、版本、退避条件，未知来源不计入积压。
                    await db.ExecuteAsync("""
                        INSERT INTO sys_article_job(kind,status,last_id,succeeded,failed,pending_count,update_time)
                        SELECT 'incremental','completed',@last,@ok,@failed,count(*),clock_timestamp() FROM (
                        """ + Candidates + ") AS pending", ct,
                        [.. Parameters(), new DataParameter("last", last), new DataParameter("ok", rows.Count - failed),
                            new DataParameter("failed", failed)]);
                    await db.ExecuteAsync("""
                        DELETE FROM sys_article_job WHERE id IN (
                            SELECT id FROM (
                                SELECT id,row_number() OVER(PARTITION BY kind ORDER BY update_time DESC,id DESC) AS rn
                                FROM sys_article_job WHERE status='completed'
                            ) AS history WHERE rn>100
                        )
                        """, ct);
                }
                await transaction.CommitAsync(ct);
                return (rows.Count - failed, failed, last);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
        catch (Exception ex) when (ex is Npgsql.NpgsqlException or LinqToDBException or TimeoutException)
        {
            throw new KDbException(ex);
        }
    }
}
