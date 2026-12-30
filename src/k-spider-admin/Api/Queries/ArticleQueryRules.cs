using System.Globalization;

namespace KSpider.Admin.Api.Queries;

/// <summary>文章列表和作业历史在查库前严格校验参数。无效输入不能被通用分页钳制或扩大为无条件查询。</summary>
internal static class ArticleQueryRules
{
    /// <summary>关键词只去首尾空白，保留字面字符。日期两端均为固定东八区零点对应的 UTC 时间。</summary>
    internal sealed record Filter(string? Keyword, DateTimeOffset? From, DateTimeOffset? To);

    /// <summary>长度按原始输入限制。末日的排他上界交给数据库计算，避免最大年份在客户端溢出。</summary>
    internal static Filter? Parse(int page, int size, long? channelId, string? status, string? keyword,
        string? publishedFrom, string? publishedTo)
    {
        if (!ValidPage(page, size) || channelId is <= 0 || status is not (null or "failed" or "success")
            || !TryMidnight(publishedFrom, out var from) || !TryMidnight(publishedTo, out var to) || from > to
            || keyword?.Length > 200 || keyword?.Contains('\0') == true)
        {
            return null;
        }
        return new Filter(string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim(), from, to);
    }

    /// <summary>作业状态与文章状态的取值不同，只共享分页边界。</summary>
    internal static bool ValidHistory(int page, int size, long? id, string? kind, string? status) =>
        ValidPage(page, size) && (id is null or > 0) && (kind is null or "incremental" or "replay")
        && (status is null or "queued" or "paused" or "completed");

    private static bool ValidPage(int page, int size) => page > 0 && size is >= 1 and <= 100;

    private static bool TryMidnight(string? value, out DateTimeOffset? midnight)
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
}
