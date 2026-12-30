namespace KSpider.Admin.Repository.Models;

/// <summary>
///     仓储分页结果。
/// </summary>
/// <param name="Items">当前页数据。</param>
/// <param name="Page">页码，从 1 开始。</param>
/// <param name="PageSize">每页数量。</param>
/// <param name="Total">满足条件的总行数。</param>
public sealed record PageResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long Total);

/// <summary>沿用管理列表对越界参数的钳制规则。文章检索等严格校验的接口仍由各自服务拒绝非法输入。</summary>
internal readonly struct PageWindow(int page, int pageSize)
{
    internal int Page { get; } = Math.Max(1, page);
    internal int PageSize { get; } = Math.Clamp(pageSize, 1, 100);

    // 先提升到 64 位，避免合法页码乘以页大小后绕回首页或变成负数。
    internal long Offset => (Page - 1L) * PageSize;
}
