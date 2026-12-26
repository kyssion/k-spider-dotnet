namespace KSpider.Admin.Api.Contracts;

/// <summary>闭区间始终使用详情编号，避免与文章表主键混用。</summary>
internal sealed record ReplayRequest(long FromId, long ToId, Guid? RequestId = null);
