using KSpider.Admin.Api.Contracts;
using KSpider.Admin.Api.Queries;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace KSpider.Admin.Api.Endpoints;

/// <summary>
///     控制台管理端点：渠道、任务、节点与分类查询。
/// </summary>
public static class ManagementEndpoints
{
    /// <summary>
    ///     映射 /api 管理端点组。
    /// </summary>
    /// <param name="endpoints">端点路由构建器。</param>
    public static IEndpointRouteBuilder MapManagementEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api");

        group.MapConfigurationEndpoints();
        group.MapOperationsEndpoints();
        group.MapGet("/overview", GetOverviewAsync);
        group.MapGet("/channels", ListChannelsAsync);
        group.MapGet("/channels/{id:long}", GetChannelAsync);
        group.MapPost("/channels/{id:long}/run", async (long id, SchedulerLoop scheduler, CancellationToken ct) =>
        {
            var (taskId, error) = await scheduler.RunChannelAsync(id, ct);
            return error switch
            {
                null => Results.Json(new { taskId }, statusCode: StatusCodes.Status202Accepted),
                "not_found" => Results.NotFound(new ApiError(error)),
                "validation" => Results.BadRequest(new ApiError(error, "采集规则无效")),
                _ => Results.Conflict(new ApiError("conflict", error)),
            };
        });
        group.MapPost("/channels/{id:long}/pause", PauseChannelAsync);
        group.MapPost("/channels/{id:long}/resume", ResumeChannelAsync);
        group.MapGet("/channel-categories", ListCategoriesAsync);
        group.MapGet("/channel-categories/{id:long}", GetCategoryAsync);

        group.MapGet("/tasks", ListTasksAsync);
        group.MapGet("/tasks/{id:long}", GetTaskAsync);
        group.MapPost("/tasks/{id:long}/cancel", CancelTaskAsync);
        group.MapPost("/tasks/{id:long}/retry", RetryTaskAsync);

        group.MapGet("/nodes", ListNodesAsync);
        group.MapGet("/nodes/{nodeId:guid}", GetNodeAsync);

        return endpoints;
    }

    private static async Task<IResult> GetOverviewAsync(
        OverviewQueryService query,
        CancellationToken cancellationToken)
    {
        return Results.Ok(await query.GetAsync(cancellationToken));
    }

    private static async Task<IResult> ListChannelsAsync(
        ChannelQueryService query,
        CancellationToken cancellationToken,
        int page = 1,
        int pageSize = 20,
        long? categoryId = null,
        string? status = null)
    {
        return Results.Ok(await query.QueryAsync(
            new ChannelQuery(page, pageSize, categoryId, status),
            cancellationToken));
    }

    private static async Task<IResult> GetChannelAsync(
        long id,
        ChannelQueryService query,
        CancellationToken cancellationToken)
    {
        var channel = await query.GetAsync(id, cancellationToken);
        return channel is null ? Results.NotFound(new ApiError("not_found")) : Results.Ok(channel);
    }

    private static async Task<IResult> PauseChannelAsync(
        long id,
        ChannelCommandService commands,
        CancellationToken cancellationToken)
    {
        // 用户系统暂缓期间无操作者身份（ADR 0014）；审计只记渠道与动作。
        return MapChannelCommand(await commands.PauseAsync(id, cancellationToken));
    }

    private static async Task<IResult> ResumeChannelAsync(
        long id,
        ChannelCommandService commands,
        CancellationToken cancellationToken)
    {
        return MapChannelCommand(await commands.ResumeAsync(id, cancellationToken));
    }

    private static async Task<IResult> ListCategoriesAsync(
        ChannelQueryService query,
        CancellationToken cancellationToken)
    {
        return Results.Ok(await query.ListCategoriesAsync(cancellationToken));
    }

    private static async Task<IResult> GetCategoryAsync(
        long id,
        ChannelQueryService query,
        CancellationToken cancellationToken)
    {
        // 与分类树复用同一个节点视图，允许直接读取新增响应中的 Location。
        var category = (await query.ListCategoriesAsync(cancellationToken)).FirstOrDefault(item => item.Id == id);
        return category is null ? Results.NotFound(new ApiError("not_found")) : Results.Ok(category);
    }

    private static async Task<IResult> ListTasksAsync(
        TaskQueryService query,
        CancellationToken cancellationToken,
        int page = 1,
        int pageSize = 20,
        string? status = null,
        Guid? nodeId = null)
    {
        return Results.Ok(await query.QueryAsync(
            new TaskQuery(page, pageSize, status, nodeId),
            cancellationToken));
    }

    private static async Task<IResult> GetTaskAsync(
        long id,
        TaskQueryService query,
        CancellationToken cancellationToken)
    {
        var task = await query.GetAsync(id, cancellationToken);
        return task is null ? Results.NotFound(new ApiError("not_found")) : Results.Ok(task);
    }

    /// <summary>客户端只传任务 ID，错误提示区分未派发和已尝试但下行失败。</summary>
    private static async Task<IResult> RetryTaskAsync(
        long id, TaskRetryService retries, CancellationToken cancellationToken)
    {
        static IResult Conflict(string message) => Results.Conflict(new ApiError("conflict", message));

        return await retries.RetryAsync(id, cancellationToken) switch
        {
            RetryOutcome.Dispatched => Results.NoContent(),
            RetryOutcome.NotFound => Results.NotFound(new ApiError("not_found", "任务不存在或已被清理")),
            RetryOutcome.NotFailed => Conflict("只有推送失败或运行失败的任务可以重新执行"),
            RetryOutcome.InvalidTask => Conflict("任务类型或原始执行配置无效，无法重新执行"),
            RetryOutcome.Inactive => Conflict("渠道未启用或已不存在，无法重新执行"),
            RetryOutcome.Busy => Conflict("该渠道已有其他任务或匹配节点已满，请稍后重试"),
            RetryOutcome.Unavailable => Conflict("没有匹配的空闲节点，请检查节点负载、连接、适配器和允许域名"),
            RetryOutcome.Conflict => Conflict("任务或渠道状态已变化，请刷新后再试"),
            RetryOutcome.DispatchFailed => Results.Json(
                new ApiError("dispatch_failed", "推送失败，请检查节点连接后重试"), statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => throw new InvalidOperationException("未知的重试结果"),
        };
    }

    private static async Task<IResult> CancelTaskAsync(
        long id,
        IAdminTaskService adminTasks,
        CancellationToken cancellationToken,
        string? reason = null)
    {
        var result = await adminTasks.TryCancelAsync(
            id,
            string.IsNullOrWhiteSpace(reason) ? "人工取消" : reason,
            cancellationToken);

        return result.Outcome switch
        {
            TaskTransitionOutcome.Applied => Results.NoContent(),
            TaskTransitionOutcome.NotFound => Results.NotFound(new ApiError("not_found")),
            TaskTransitionOutcome.Conflict or TaskTransitionOutcome.InvalidTransition or
                TaskTransitionOutcome.FailLimitReached => Results.Conflict(new ApiError("conflict")),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
        };
    }

    private static async Task<IResult> ListNodesAsync(
        NodeQueryService query,
        CancellationToken cancellationToken)
    {
        return Results.Ok(await query.ListAsync(cancellationToken));
    }

    private static async Task<IResult> GetNodeAsync(
        Guid nodeId,
        NodeQueryService query,
        CancellationToken cancellationToken)
    {
        var node = await query.GetAsync(nodeId, cancellationToken);
        return node is null ? Results.NotFound(new ApiError("not_found")) : Results.Ok(node);
    }

    private static IResult MapChannelCommand(ChannelCommandOutcome outcome)
    {
        return outcome switch
        {
            ChannelCommandOutcome.Success => Results.NoContent(),
            ChannelCommandOutcome.NotFound => Results.NotFound(new ApiError("not_found")),
            ChannelCommandOutcome.Conflict => Results.Conflict(new ApiError("conflict")),
            _ => Results.StatusCode(StatusCodes.Status500InternalServerError),
        };
    }
}
