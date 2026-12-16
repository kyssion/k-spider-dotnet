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

    public List<AdapterCatalogRow> Catalog { get; } = [];

    public Task<IReadOnlyList<AdapterCatalogRow>> ListAdapterCatalogAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AdapterCatalogRow>>(Catalog);

    public List<AdapterOption> Adapters { get; } = [];

    public HashSet<long> ReferencedChannels { get; } = [];

    public Task<IReadOnlyList<AdapterOption>> ListAdaptersAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AdapterOption>>(Adapters);

    public Task<WriteResult> SaveCategoryAsync(long? id, CategoryInput input, CancellationToken cancellationToken)
    {
        var current = _categories.Find(item => item.Id == id);
        if (id.HasValue && current is null)
        {
            return Task.FromResult(new WriteResult(WriteStatus.NotFound));
        }

        var parent = _categories.Find(item => item.Id == input.ParentId);
        if ((input.ParentId.HasValue && parent is null) || (parent is not null && current is not null &&
            (parent == current || parent.Path.StartsWith(current.Path + "/", StringComparison.Ordinal))))
        {
            return Task.FromResult(WriteResult.Conflict("无效的父级"));
        }

        var path = (parent is null ? "" : parent.Path + "/") +
            (current?.Name == input.Name ? current.Path.Split('/')[^1] : input.Name);
        if (_categories.Exists(item => item.Id != id && item.Path == path))
        {
            return Task.FromResult(WriteResult.Conflict("路径重复"));
        }

        if (current is not null)
        {
            _categories.Remove(current);
            for (var i = 0; i < _categories.Count; i++)
            {
                var child = _categories[i];
                if (child.Path.StartsWith(current.Path + "/", StringComparison.Ordinal))
                {
                    _categories[i] = child with { Path = path + child.Path[current.Path.Length..] };
                }
            }
        }

        var key = id ?? (_categories.Select(item => item.Id).DefaultIfEmpty().Max() + 1);
        _categories.Add(new ChannelCategoryRecord(key, input.ParentId, input.Name, path, input.SortNo, input.Status));
        return Task.FromResult(new WriteResult(WriteStatus.Applied, key));
    }

    public Task<WriteResult> DeleteCategoryAsync(long id, CancellationToken cancellationToken)
    {
        if (_categories.Exists(item => item.ParentId == id) || Channels.Any(item => item.CategoryId == id))
        {
            return Task.FromResult(WriteResult.Conflict("分类非空"));
        }

        var removed = _categories.RemoveAll(item => item.Id == id);
        return Task.FromResult(new WriteResult(removed == 0 ? WriteStatus.NotFound : WriteStatus.Applied, id));
    }

    public Task<WriteResult> SaveChannelAsync(long? id, ChannelInput input, CancellationToken cancellationToken)
    {
        var key = id ?? (_channels.Keys.DefaultIfEmpty().Max() + 1);
        var current = _channels.GetValueOrDefault(key);
        if (current?.Status == "retired" || !_categories.Exists(item => item.Id == input.CategoryId) ||
            Channels.Any(item => item.Id != id && item.CategoryId == input.CategoryId && item.ChannelName == input.ChannelName))
        {
            return Task.FromResult(WriteResult.Conflict("分类、渠道名称或状态冲突"));
        }

        _channels[key] = new ChannelRecord(key, input.CategoryId, input.ChannelName, input.SourceAdapter,
            input.DetailAdapter, input.WriteMode, input.RetentionDays, input.ScheduleJson, input.Status,
            input.ExtraJson, current?.CreateTime ?? DateTime.UtcNow, DateTime.UtcNow);
        return Task.FromResult(new WriteResult(WriteStatus.Applied, key));
    }

    public Task<WriteResult> DeleteChannelAsync(long id, CancellationToken cancellationToken)
    {
        if (ReferencedChannels.Contains(id))
        {
            return Task.FromResult(WriteResult.Conflict("存在资源或任务引用"));
        }

        return Task.FromResult(new WriteResult(_channels.Remove(id) ? WriteStatus.Applied : WriteStatus.NotFound, id));
    }

    public Task<bool> UpdateStatusAsync(long id, string status, CancellationToken cancellationToken)
    {
        if (!_channels.TryGetValue(id, out var channel) || channel.Status == "retired")
        {
            return Task.FromResult(false);
        }

        _channels[id] = channel with { Status = status, UpdateTime = DateTime.UtcNow };
        return Task.FromResult(true);
    }
}
