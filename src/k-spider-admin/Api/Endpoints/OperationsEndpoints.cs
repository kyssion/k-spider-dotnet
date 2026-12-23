using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Api.Queries;
using KSpider.Admin.Reconciliation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace KSpider.Admin.Api.Endpoints;

/// <summary>查询独立加工结果，重放只登记请求，不在 HTTP 线程同步执行。</summary>
internal static class OperationsEndpoints
{
    internal static void MapOperationsEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/articles", async (ArticleService articles, CancellationToken ct, int page = 1,
            int pageSize = 20, long? channelId = null, string? status = null, string? q = null) =>
            await articles.ListAsync(page, pageSize, channelId, status, q, ct) is { } result
                ? Results.Ok(result)
                : Results.BadRequest(new ApiError("validation")));
        group.MapGet("/articles/{id:long}", async (long id, ArticleService articles, CancellationToken ct) =>
            await articles.GetAsync(id, ct) is { } row ? Results.Ok(row) : Results.NotFound(new ApiError("not_found")));
        group.MapGet("/article-jobs", (ArticleService articles, CancellationToken ct) => articles.JobsAsync(ct));
        group.MapPost("/article-jobs", async (ReplayRequest input, ArticleService articles, CancellationToken ct) =>
            await articles.EnqueueAsync(input, ct) is long id
                ? Results.Json(new { id }, statusCode: StatusCodes.Status202Accepted)
                : Results.BadRequest(new ApiError("validation")));
        group.MapGet("/operations", (OperationsQuery query, CancellationToken ct) => query.ReadAsync(ct));
    }
}
