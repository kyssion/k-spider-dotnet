using System.Globalization;
using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Repository.Postgres;

namespace KSpider.Admin.Api.Queries;

/// <summary>统一文章筛选、分页和重放边界。重放只入队，不在管理进程执行解析。</summary>
internal sealed class ArticleService(PostgresArticleRepository store)
{
    /// <summary>非法过滤条件不降级为全表查询，关键词中的通配符按普通字符处理。</summary>
    internal async Task<PageResponse<ArticleView>?> ListAsync(int page, int size, long? channelId,
        string? status, string? keyword, CancellationToken ct, string? publishedFrom = null, string? publishedTo = null)
    {
        // 固定东八区日界，不受浏览器、宿主或数据库会话的默认时区影响。
        static bool TryMidnight(string? value, out DateTimeOffset? midnight)
        {
            midnight = null;
            if (value is null)
            {
                return true;
            }
            if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                || day.Year <= 1)
            {
                return false;
            }
            midnight = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8)).ToUniversalTime();
            return true;
        }
        if (page < 1 || size is < 1 or > 100 || channelId is <= 0 || status is not (null or "failed" or "success")
            || !TryMidnight(publishedFrom, out var from) || !TryMidnight(publishedTo, out var to) || from > to
            || keyword?.Length > 200 || keyword?.Contains('\0') == true)
        {
            return null;
        }
        var result = await store.ListAsync(page, size, channelId, status,
            string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim(), from, to, ct);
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
        if (page < 1 || size is < 1 or > 100 || id is <= 0 || kind is not (null or "incremental" or "replay")
            || status is not (null or "queued" or "paused" or "completed"))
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
