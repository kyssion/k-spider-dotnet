using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Api.Queries;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;

namespace KSpider.Admin.Api.Endpoints;

/// <summary>分类及渠道维护端点，查询与旧的启停接口保留在原路由。</summary>
internal static class ConfigurationEndpoints
{
    public static void MapConfigurationEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/crawler-adapters", (ConfigurationService service, CancellationToken ct) =>
            service.AdaptersAsync(ct));
        group.MapGet("/crawler-adapters/catalog", (AdapterCatalogQueryService service, CancellationToken ct) =>
            service.GetAsync(ct));

        group.MapPost("/channel-categories", async (CategoryInput input, ConfigurationService service, CancellationToken ct) =>
            Respond(await service.SaveCategoryAsync(null, input, ct), "/api/channel-categories"));
        group.MapPut("/channel-categories/{id:long}", async (long id, CategoryInput input, ConfigurationService service, CancellationToken ct) =>
            Respond(await service.SaveCategoryAsync(id, input, ct)));
        group.MapDelete("/channel-categories/{id:long}", async (long id, ConfigurationService service, CancellationToken ct) =>
            Respond(await service.DeleteCategoryAsync(id, ct)));

        group.MapPost("/channels", async (ChannelInput input, ConfigurationService service, CancellationToken ct) =>
            Respond(await service.SaveChannelAsync(null, input, ct), "/api/channels"));
        group.MapPut("/channels/{id:long}", async (long id, ChannelInput input, ConfigurationService service, CancellationToken ct) =>
            Respond(await service.SaveChannelAsync(id, input, ct)));
        group.MapDelete("/channels/{id:long}", async (long id, ConfigurationService service, CancellationToken ct) =>
            Respond(await service.DeleteChannelAsync(id, ct)));
    }

    private static IResult Respond(WriteResult result, string? collection = null) =>
        result.Status switch
        {
            WriteStatus.Applied when collection is not null =>
                Results.Created($"{collection}/{result.Id}", new { result.Id }),
            WriteStatus.Applied => Results.NoContent(),
            WriteStatus.NotFound => Results.NotFound(new ApiError("not_found")),
            WriteStatus.Invalid => Results.BadRequest(new ApiError("validation", result.Message)),
            WriteStatus.Conflict => Results.Conflict(new ApiError("conflict", result.Message)),
            _ => throw new InvalidOperationException("无法识别配置维护结果"),
        };
}
