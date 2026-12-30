using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;

namespace KSpider.Admin.Tests.TestSupport;

internal sealed class FakeOverviewRepository : IOverviewRepository
{
    public OverviewSnapshot Snapshot { get; set; } = new(
        new ChannelStatusCounts(0, 0, 0, 0),
        0,
        new Dictionary<string, long>(),
        new NodeStatusCounts(0, 0, 0),
        []);

    public Task<OverviewSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult(Snapshot);
    }
}

internal sealed class FakeRawDataRepository : IRawDataRepository
{
    public RawDataSourceQuery? LastQuery { get; private set; }

    public List<RawDataSourceRecord> Sources { get; } = [];

    public List<RawDataDetailRecord> Details { get; } = [];

    public Task<PageResult<RawDataSourceRecord>> QuerySourcesAsync(
        RawDataSourceQuery query,
        CancellationToken cancellationToken)
    {
        LastQuery = query;
        return Task.FromResult(FakePagination.Slice(Sources, query.Page, query.PageSize));
    }

    public Task<RawDataSourceRecord?> GetSourceAsync(long id, CancellationToken cancellationToken)
    {
        return Task.FromResult(Sources.FirstOrDefault(source => source.Id == id));
    }

    public Task<bool> SourceExistsAsync(long id, CancellationToken cancellationToken)
    {
        return Task.FromResult(Sources.Any(source => source.Id == id));
    }

    public Task<PageResult<RawDataDetailRecord>> QueryDetailsAsync(
        long sourceId,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var sourceDetails = Details.Where(detail => detail.SourceId == sourceId).ToList();
        return Task.FromResult(FakePagination.Slice(sourceDetails, page, pageSize));
    }

    public Task<RawDataDetailRecord?> GetDetailAsync(long id, CancellationToken cancellationToken)
    {
        return Task.FromResult(Details.FirstOrDefault(detail => detail.Id == id));
    }
}
