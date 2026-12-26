using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Api.Queries;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Models;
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
            int pageSize = 20, long? channelId = null, string? status = null, string? q = null,
            string? publishedFrom = null, string? publishedTo = null) =>
            await articles.ListAsync(page, pageSize, channelId, status, q, ct, publishedFrom, publishedTo) is { } result
                ? Results.Ok(result)
                : Results.BadRequest(new ApiError("validation")));
        group.MapGet("/articles/{id:long}", async (long id, ArticleService articles, CancellationToken ct) =>
            await articles.GetAsync(id, ct) is { } row ? Results.Ok(row) : Results.NotFound(new ApiError("not_found")));
        group.MapGet("/article-jobs", (ArticleService articles, CancellationToken ct) => articles.JobsAsync(ct));
        group.MapGet("/article-jobs/history", async (ArticleService articles, CancellationToken ct, int page = 1,
            int pageSize = 20, long? id = null, string? kind = null, string? status = null) =>
            await articles.HistoryAsync(page, pageSize, id, kind, status, ct) is { } result
                ? Results.Ok(result)
                : Results.BadRequest(new ApiError("validation")));
        group.MapPost("/article-jobs/{id:long}/resume", async Task<IResult> (long id, ArticleService articles, CancellationToken ct) =>
        {
            if (id < 1)
            {
                return Results.BadRequest(new ApiError("validation"));
            }
            return await articles.ResumeAsync(id, ct) switch
            {
                1 => Results.NoContent(),
                0 => Results.Conflict(new ApiError("conflict", "只允许恢复暂停的重放，请刷新作业状态")),
                _ => Results.NotFound(new ApiError("not_found")),
            };
        });
        group.MapPost("/article-jobs", async Task<IResult> (ReplayRequest input, ArticleService articles, CancellationToken ct) =>
        {
            var result = await articles.EnqueueAsync(input, ct);
            return result.Status switch
            {
                WriteStatus.Applied => Results.Json(new { id = result.Id }, statusCode: StatusCodes.Status202Accepted),
                WriteStatus.Conflict => Results.Conflict(new ApiError("conflict", result.Message)),
                _ => Results.BadRequest(new ApiError("validation")),
            };
        });
        group.MapGet("/article-faults", async Task<IResult> (ArticleService articles, CancellationToken ct, long after = 0) =>
            after < 0 ? Results.BadRequest(new ApiError("validation")) : Results.Ok(await articles.FaultsAsync(after, ct)));
        group.MapPost("/article-faults/{id:long}/resume", async Task<IResult> (long id, ArticleService articles, CancellationToken ct) =>
        {
            if (id < 1)
            {
                return Results.BadRequest(new ApiError("validation"));
            }
            return await articles.ResumeFaultAsync(id, ct) == 1 ? Results.NoContent()
                : Results.Conflict(new ApiError("conflict", "隔离记录已变化或未暂停，请刷新后核对"));
        });
        group.MapGet("/detail-faults", async Task<IResult> (OperationsQuery query, CancellationToken ct, long after = 0) =>
            after < 0 ? Results.BadRequest(new ApiError("validation")) : Results.Ok(await query.DetailFaultsAsync(after, ct)));
        group.MapPost("/detail-faults/{id:long}/resume", async Task<IResult> (long id, OperationsQuery query, CancellationToken ct) =>
        {
            if (id < 1)
            {
                return Results.BadRequest(new ApiError("validation"));
            }
            return await query.ResumeDetailAsync(id, ct) == 1 ? Results.NoContent()
                : Results.Conflict(new ApiError("conflict", "详情隔离记录已变化或未暂停，请刷新后核对"));
        });
        // 使用字符串绑定，以便编号格式错误时也能返回统一的校验错误。
        group.MapPost("/host-reviews/{id}/resume", async Task<IResult> (string id, OperationsQuery query, CancellationToken ct) =>
        {
            if (!Guid.TryParse(id, out var review) || review == Guid.Empty)
            {
                return Results.BadRequest(new ApiError("validation"));
            }
            return await query.ResumeHostAsync(review, ct) == 1 ? Results.NoContent()
                : Results.Conflict(new ApiError("conflict", "许可已变化、未到期或仍在冷却，请刷新后核对"));
        });
        group.MapGet("/operations/article-quality", (OperationsQuery query, CancellationToken ct) => query.ArticleQualityAsync(ct));
        group.MapGet("/operations/trends", async Task<IResult> (OperationsQuery query, CancellationToken ct, string window = "24h") =>
            window is "24h" or "7d" ? Results.Ok(await query.TrendsAsync(window == "7d", ct))
                : Results.BadRequest(new ApiError("validation")));
        group.MapGet("/operations", (OperationsQuery query, CancellationToken ct) => query.ReadAsync(ct));
    }
}
