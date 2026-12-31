using KSpider.Admin.Common.Logging;
using KSpider.Admin.Tasks.Abstractions;
using Microsoft.Extensions.Logging;

namespace KSpider.Admin.Tasks;

/// <summary>只处理已取得派发权的任务包。选点、互斥和回写冲突的解释仍由各入口负责。</summary>
internal sealed class DispatchDelivery(INodeDispatcher dispatcher, IAdminTaskService tasks, ILogger logger)
{
    /// <summary>下行一次，按发出的任务编号和代次条件回写。失联或取消直接交给调用方，不能推断是否需要重发。</summary>
    /// <returns>下行是否成功，以及独立的状态迁移结果。节点可能先接手，也可能已有新代次。</returns>
    internal async Task<(bool Sent, TaskTransitionResult Transition)> SendAsync(
        Guid nodeId, DispatchRequest request, string failureReason, CancellationToken ct)
    {
        var id = request.TaskId;
        var token = request.DispatchToken;
        if (await dispatcher.DispatchAsync(nodeId, request, ct))
        {
            return (true, await tasks.MarkPushedAsync(id, token, ct));
        }

        // 写失败状态也可能失联，先留下该入口的下行失败原因。
        AdminLog.DispatchFailed(logger, id, nodeId, failureReason);
        return (false, await tasks.MarkPushFailedAsync(id, token, failureReason, ct));
    }
}
