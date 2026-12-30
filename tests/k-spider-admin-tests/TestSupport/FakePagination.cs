using KSpider.Admin.Repository.Models;

namespace KSpider.Admin.Tests.TestSupport;

/// <summary>内存仓储先统计筛选后的总数，偏移越界直接返回空页，避免把 long 强转为负数再交给 Skip。</summary>
internal static class FakePagination
{
    internal static PageResult<T> Slice<T>(IReadOnlyList<T> rows, int page, int pageSize)
    {
        var window = new PageWindow(page, pageSize);
        var items = window.Offset >= rows.Count ? [] : rows.Skip((int)window.Offset).Take(window.PageSize).ToList();
        return new PageResult<T>(items, window.Page, window.PageSize, rows.Count);
    }
}
