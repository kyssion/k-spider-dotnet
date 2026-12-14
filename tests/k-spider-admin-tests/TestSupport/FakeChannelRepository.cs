using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;

namespace KSpider.Admin.Tests.TestSupport;

/// <summary>
///     内存渠道仓储：供 HTTP 行为测试验证启停命令与调度读取，不触真实数据库。
/// </summary>
internal sealed class FakeChannelRepository : IChannelRepository
{
    private readonly Dictionary<long, ChannelRecord> _channels = new();
    private readonly List<ChannelCategoryRecord> _categories = [];

    public IReadOnlyCollection<ChannelRecord> Channels => _channels.Values;

    /// <summary>故障注入缝：非 null 时 QueryAsync 抛出该异常，供异常边界测试使用。</summary>
    public Exception? QueryException { get; set; }

    public void Seed(ChannelRecord channel)
    {
        _channels[channel.Id] = channel;
    }

    public void SeedCategory(ChannelCategoryRecord category)
    {
        _categories.Add(category);
    }

    public Task<IReadOnlyList<ChannelRecord>> ListActiveForSchedulingAsync(CancellationToken cancellationToken)
    {
        // 与真实仓储一致：调度只读 active 渠道，暂停的渠道不再产生新任务。
        return Task.FromResult<IReadOnlyList<ChannelRecord>>(
            _channels.Values.Where(channel => channel.Status == "active").ToList());
    }

    public Task<ChannelRecord?> GetAsync(long id, CancellationToken cancellationToken)
    {
        return Task.FromResult(_channels.GetValueOrDefault(id));
    }

    public Task<PageResult<ChannelRecord>> QueryAsync(ChannelQuery query, CancellationToken cancellationToken)
    {
        if (QueryException is not null)
        {
            throw QueryException;
        }

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);
        var filtered = _channels.Values
            .Where(channel => query.CategoryId is null || channel.CategoryId == query.CategoryId)
            .Where(channel => query.Status is null || channel.Status == query.Status)
            .OrderBy(channel => channel.Id)
            .ToList();
        var items = filtered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult(new PageResult<ChannelRecord>(items, page, pageSize, filtered.Count));
    }

    public Task<IReadOnlyList<ChannelCategoryRecord>> ListCategoriesAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<ChannelCategoryRecord>>(_categories.ToList());
    }

    public Task<bool> UpdateStatusAsync(long id, string status, CancellationToken cancellationToken)
    {
        if (!_channels.TryGetValue(id, out var channel))
        {
            return Task.FromResult(false);
        }

        _channels[id] = channel with { Status = status, UpdateTime = DateTime.UtcNow };
        return Task.FromResult(true);
    }
}
