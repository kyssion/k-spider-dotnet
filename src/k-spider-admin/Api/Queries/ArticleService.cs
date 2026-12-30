using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;

namespace KSpider.Admin.Api.Queries;

/// <summary>仅将通过校验的筛选条件交给仓储。重放只入队，不在管理进程执行解析。</summary>
internal sealed class ArticleService(PostgresArticleRepository store)
{
    /// <summary>非法过滤条件不降级为全表查询，关键词中的通配符按普通字符处理。</summary>
    internal async Task<PageResponse<ArticleView>?> ListAsync(int page, int size, long? channelId,
        string? status, string? keyword, CancellationToken ct, string? publishedFrom = null, string? publishedTo = null)
    {
        var filter = ArticleQueryRules.Parse(page, size, channelId, status, keyword, publishedFrom, publishedTo);
        if (filter is null)
        {
            return null;
        }
        var result = await store.ListAsync(page, size, channelId, status, filter.Keyword, filter.From, filter.To, ct);
        return new PageResponse<ArticleView>(result.Items, result.Page, result.PageSize, result.Total);
    }

    /// <summary>只有单条查询读取正文。</summary>
    internal Task<ArticleView?> GetAsync(long id, CancellationToken ct) => store.GetAsync(id, ct);

    /// <summary>展示最近提交的进度，存储故障时保留上一次提交的游标。</summary>
    internal Task<List<ArticleJobView>> JobsAsync(CancellationToken ct) => store.JobsAsync(ct);

    /// <summary>编号、类型和状态可以组合筛选，非法值不得扩大查询范围。</summary>
    internal async Task<PageResponse<ArticleJobView>?> HistoryAsync(int page, int size, long? id, string? kind,
        string? status, CancellationToken ct)
    {
        if (!ArticleQueryRules.ValidHistory(page, size, id, kind, status))
        {
            return null;
        }
        var result = await store.HistoryAsync(page, size, id, kind, status, ct);
        return new PageResponse<ArticleJobView>(result.Items, result.Page, result.PageSize, result.Total);
    }

    /// <summary>恢复原作业不重复创建，冲突由 HTTP 层提示刷新。</summary>
    internal Task<int> ResumeAsync(long id, CancellationToken ct) => store.ResumeAsync(id, ct);

    internal Task<List<ArticleFaultView>> FaultsAsync(long after, CancellationToken ct) => store.FaultsAsync(after, ct);

    internal Task<int> ResumeFaultAsync(long id, CancellationToken ct) => store.ResumeFaultAsync(id, ct);

    /// <summary>缺少端点或倒置的区间必须拒绝，避免误重放全部详情。</summary>
    internal async Task<WriteResult> EnqueueAsync(ReplayRequest input, CancellationToken ct)
    {
        if (input.FromId <= 0 || input.ToId < input.FromId || input.RequestId == Guid.Empty)
        {
            return new WriteResult(WriteStatus.Invalid);
        }
        return await store.EnqueueAsync(input.FromId, input.ToId, input.RequestId, ct) is long id
            ? new WriteResult(WriteStatus.Applied, id)
            : WriteResult.Conflict("该请求编号已用于另一个重放区间");
    }
}
