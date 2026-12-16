using KSpider.Admin.Repository.Models;

namespace KSpider.Admin.Repository.Abstractions;

/// <summary>
///     channel / channel_category 数据访问边界。
/// </summary>
/// <remarks>
///     调度只读取 active 渠道；渠道启停命令与查询走同一仓储，保证状态字段只有一个写入口。
/// </remarks>
public interface IChannelRepository
{
    /// <summary>
    ///     读取所有 active 渠道，供调度循环判断到期。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<IReadOnlyList<ChannelRecord>> ListActiveForSchedulingAsync(CancellationToken cancellationToken);

    /// <summary>
    ///     按主键读取渠道。
    /// </summary>
    /// <param name="id">渠道主键。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<ChannelRecord?> GetAsync(long id, CancellationToken cancellationToken);

    /// <summary>
    ///     分页查询渠道。
    /// </summary>
    /// <param name="query">分类、状态与分页条件。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<PageResult<ChannelRecord>> QueryAsync(ChannelQuery query, CancellationToken cancellationToken);

    /// <summary>
    ///     读取渠道分类树。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    Task<IReadOnlyList<ChannelCategoryRecord>> ListCategoriesAsync(CancellationToken cancellationToken);

    /// <summary>读取适配器目录，供配置选择和保存前校验。</summary>
    Task<IReadOnlyList<AdapterOption>> ListAdaptersAsync(CancellationToken cancellationToken);

    /// <summary>一次读取完整目录与渠道引用，未被渠道引用的适配器也需保留。</summary>
    Task<IReadOnlyList<AdapterCatalogRow>> ListAdapterCatalogAsync(CancellationToken cancellationToken);

    /// <summary>在同一事务内校验父链并重写子树路径；空主键表示新增。</summary>
    Task<WriteResult> SaveCategoryAsync(long? id, CategoryInput input, CancellationToken cancellationToken);

    /// <summary>仅允许删除未被引用的空分类。</summary>
    Task<WriteResult> DeleteCategoryAsync(long id, CancellationToken cancellationToken);

    /// <summary>写入完整配置，不更新已经退役的渠道；空主键表示新增。</summary>
    Task<WriteResult> SaveChannelAsync(long? id, ChannelInput input, CancellationToken cancellationToken);

    /// <summary>只删除不存在采集资源和任务引用的渠道。</summary>
    Task<WriteResult> DeleteChannelAsync(long id, CancellationToken cancellationToken);

    /// <summary>
    ///     更新渠道状态（active / paused / retired）。
    /// </summary>
    /// <param name="id">渠道主键。</param>
    /// <param name="status">目标状态；调用方保证取值合法。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>目标行存在并更新成功返回 true。</returns>
    Task<bool> UpdateStatusAsync(long id, string status, CancellationToken cancellationToken);
}
