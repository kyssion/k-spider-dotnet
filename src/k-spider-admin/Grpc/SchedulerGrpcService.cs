using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Grpc.Core;
using KSpider.Admin.Common.Logging;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;
using Microsoft.Extensions.Logging;
using GrpcScheduler = KSpider.Grpc.Scheduler;

namespace KSpider.Admin.Grpc;

/// <summary>
///     admin 的 gRPC 节点入口：注册、心跳、终态回报与探测应答。
/// </summary>
/// <remarks>
///     <para>
///         每条连接的生命周期：首条消息必须是 register → 校验节点身份 → 写 sys_node 在线镜像 →
///         回 register_ack → 持续读取 heartbeat / task_result / probe_reply。
///     </para>
///     <para>
///         在线判定的事实源是内存中的 <see cref="NodeConnectionRegistry" />；sys_node 只是镜像。
///         流断开时只把节点置为 offline 墓碑，不立即重派任务，避免短暂网络抖动导致双跑；
///         真正的判死与重派由心跳超时和对账负责。
///     </para>
///     <para>
///         同一 node_id 重连时新连接会顶替旧连接；旧连接的 finally 不能把新节点写成 offline。
///     </para>
/// </remarks>
/// <param name="registry">内存节点连接注册表。</param>
/// <param name="transitions">与心跳判死共享的节点生命周期锁。</param>
/// <param name="nodes">sys_node 镜像仓储。</param>
/// <param name="handler">节点上行消息处理器。</param>
/// <param name="options">调度流凭据。</param>
/// <param name="logger">结构化日志。</param>
public sealed class SchedulerGrpcService(
    NodeConnectionRegistry registry,
    NodeLifecycle transitions,
    ISysNodeRepository nodes,
    NodeMessageHandler handler,
    IOptions<GrpcOptions> options,
    ILogger<SchedulerGrpcService> logger) : GrpcScheduler.Scheduler.SchedulerBase
{
    /// <summary>
    ///     处理节点主动发起的 Connect 双向流。
    /// </summary>
    /// <param name="requestStream">节点上行消息流。</param>
    /// <param name="responseStream">admin 下行消息流。</param>
    /// <param name="context">gRPC 调用上下文；取消即节点断开。</param>
    public override async Task Connect(
        IAsyncStreamReader<GrpcScheduler.NodeMessage> requestStream,
        IServerStreamWriter<GrpcScheduler.AdminMessage> responseStream,
        ServerCallContext context)
    {
        // 先校验传输与唯一凭据，再读取注册帧。未认证连接不能替换在线节点。
        var token = options.Value.NodeToken;
        var http = context.GetHttpContext();
        if (string.IsNullOrEmpty(token))
        {
            if (http.Connection.RemoteIpAddress is not { } peer || !System.Net.IPAddress.IsLoopback(peer))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "匿名节点仅允许回环连接"));
            }
        }
        else
        {
            var headers = context.RequestHeaders.Where(h => h.Key == "authorization").ToArray();
            if (!http.Request.IsHttps || headers.Length != 1 ||
                !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes("Bearer " + token),
                    Encoding.UTF8.GetBytes(headers[0].Value)))
            {
                throw new RpcException(new Status(StatusCode.Unauthenticated, "节点认证失败"));
            }
        }
        // Kestrel 优雅停机时会等待活动请求。长连接不能反过来等服务器强制断开，
        // 因此连首帧等待也要响应宿主停机，让已注册的节点有时间完成离线写入。
        var stopping = http.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        // 客户端可能继续发送心跳，即使 MoveNext 已取消，HTTP/2 仍可能等待请求体结束。
        // 只中止当前调度请求，不触碰同一宿主上的其他请求或已派发的采集任务。
        using var shutdown = stopping.Register(http.Abort);
        var cancellationToken = context.CancellationToken;

        if (!await requestStream.MoveNext(cancellationToken))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "缺少注册帧"));
        }

        var first = requestStream.Current;
        if (first.PayloadCase != GrpcScheduler.NodeMessage.PayloadOneofCase.Register)
        {
            AdminLog.NodeRegisterRejected(logger, "首条消息不是 register");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "首条消息必须是 register"));
        }

        var register = first.Register;
        if (!Guid.TryParse(register.NodeId, out var nodeId) || nodeId == Guid.Empty)
        {
            AdminLog.NodeRegisterRejected(logger, "node_id 不是合法 uuid");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id 必须是非空 uuid"));
        }

        if (!string.Equals(register.NodeType, NodeTypes.Crawler, StringComparison.Ordinal) &&
            !string.Equals(register.NodeType, NodeTypes.Process, StringComparison.Ordinal))
        {
            AdminLog.NodeRegisterRejected(logger, $"不支持的 node_type：{register.NodeType}");
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_type 只能是 crawler 或 process"));
        }

        var deviceJson = NormalizeDevice(register.DeviceJson);
        var connection = registry.Prepare(nodeId, register.NodeType, deviceJson, responseStream,
            register.AdapterCapabilities?.Codes, register.AdapterCapabilities?.ExecutionVersion ?? 0,
            register.AdapterCapabilities?.AllowedHosts);

        var lifecycle = transitions.For(nodeId);
        try
        {
            await lifecycle.WaitAsync(cancellationToken);
            try
            {
                await nodes.UpsertOnlineAsync(
                    new SysNodeUpsert(nodeId, register.NodeType, null, null, deviceJson, "{}"), cancellationToken);
                var ack = new GrpcScheduler.AdminMessage
                {
                    RegisterAck = new GrpcScheduler.RegisterAck { NodeId = register.NodeId },
                };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.SendTimeoutSeconds));
                if (!await connection.TrySendAsync(ack, timeout.Token))
                {
                    return;
                }
                connection.Touch(0);
                registry.Publish(connection);
                AdminLog.NodeConnected(logger, nodeId, register.NodeType);
            }
            finally
            {
                lifecycle.Release();
            }

            using var active = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, connection.Closed);
            while (await requestStream.MoveNext(active.Token) && !connection.IsClosed)
            {
                try
                {
                    await handler.HandleAsync(connection, requestStream.Current, active.Token);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || connection.IsClosed)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    // 单条消息处理失败不应断开健康节点；记日志后继续读流。
                    AdminLog.NodeMessageFailed(logger, exception, nodeId);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || connection.IsClosed)
        {
            // 节点正常断开。
        }
        catch (IOException) when (cancellationToken.IsCancellationRequested || connection.IsClosed)
        {
            // HTTP/2 对端重置流时，Kestrel 可能先报告 IO 中断。
        }
        catch (RpcException) when (cancellationToken.IsCancellationRequested || connection.IsClosed)
        {
            // 节点正常断开。
        }
        finally
        {
            await lifecycle.WaitAsync(CancellationToken.None);
            try
            {
                registry.Unregister(connection);
                connection.Close();
                AdminLog.NodeDisconnected(logger, nodeId);
                if (!registry.TryGetConnection(nodeId, out _))
                {
                    await nodes.MarkOfflineAsync(nodeId, CancellationToken.None);
                }
            }
            catch (Exception exception)
            {
                AdminLog.NodeOfflineWriteFailed(logger, exception, nodeId);
            }
            finally
            {
                lifecycle.Release();
            }
        }
    }

    private static string? NormalizeDevice(string? deviceJson)
    {
        if (string.IsNullOrWhiteSpace(deviceJson))
        {
            return null;
        }

        try
        {
            using var _ = JsonDocument.Parse(deviceJson);
            return deviceJson;
        }
        catch (JsonException)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "device_json 不是合法 JSON"));
        }
    }
}
