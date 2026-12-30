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
        var http = Authenticate(context);
        // Kestrel 优雅停机时会等待活动请求。长连接不能反过来等服务器强制断开，
        // 因此连首帧等待也要响应宿主停机，让已注册的节点有时间完成离线写入。
        var stopping = http.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        // 客户端可能继续发送心跳，即使 MoveNext 已取消，HTTP/2 仍可能等待请求体结束。
        // 只中止当前调度请求，不触碰同一宿主上的其他请求或已派发的采集任务。
        using var shutdown = stopping.Register(http.Abort);
        var cancellationToken = context.CancellationToken;
        var (connection, registrationId) = await PrepareAsync(requestStream, responseStream, cancellationToken);
        var lifecycle = transitions.For(connection.NodeId);
        NodeConnection? previous = null;
        try
        {
            await lifecycle.WaitAsync(cancellationToken);
            try
            {
                // 同一把锁内记录可能需要恢复的旧连接。只有确认成功才会替换它。
                registry.TryGetConnection(connection.NodeId, out previous);
                if (!await TryPublishAsync(connection, registrationId, cancellationToken))
                {
                    return;
                }
                // 已经取得归属，长连接不再持有被替换流和它的 HTTP 上下文。
                previous = null;
            }
            finally
            {
                lifecycle.Release();
            }

            await ReadMessagesAsync(connection, requestStream, cancellationToken);
        }
        catch (Exception ex) when ((ex is OperationCanceledException or IOException or RpcException)
            && (cancellationToken.IsCancellationRequested || connection.IsClosed))
        {
            // 正常断开、同标识替换或 HTTP/2 流重置。独立的发送超时仍须向上传播。
        }
        finally
        {
            await DisconnectAsync(connection, previous);
        }
    }

    /// <summary>认证先于读取首帧，失败时不能创建连接或修改节点镜像。</summary>
    private HttpContext Authenticate(ServerCallContext context)
    {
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
        return http;
    }

    /// <summary>校验首帧与能力声明。保留原始 UUID 文本用于回执，尚不允许调度器选中这条流。</summary>
    private async Task<(NodeConnection Connection, string RegistrationId)> PrepareAsync(
        IAsyncStreamReader<GrpcScheduler.NodeMessage> requestStream,
        IServerStreamWriter<GrpcScheduler.AdminMessage> responseStream,
        CancellationToken cancellationToken)
    {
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
        return (connection, register.NodeId);
    }

    /// <summary>调用方持有节点生命周期锁。先写镜像，再发送确认，防止派发消息抢占首帧。</summary>
    private async Task<bool> TryPublishAsync(NodeConnection connection, string registrationId, CancellationToken cancellationToken)
    {
        await WriteOnlineAsync(connection, cancellationToken);
        var ack = new GrpcScheduler.AdminMessage
        {
            RegisterAck = new GrpcScheduler.RegisterAck { NodeId = registrationId },
        };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.SendTimeoutSeconds));
        if (!await connection.TrySendAsync(ack, timeout.Token))
        {
            return false;
        }
        connection.Touch(0);
        registry.Publish(connection);
        AdminLog.NodeConnected(logger, connection.NodeId, connection.NodeType);
        return true;
    }

    /// <summary>仅从流自身取得身份与设备信息，登记和失败补偿使用同一套镜像字段。</summary>
    private Task WriteOnlineAsync(NodeConnection connection, CancellationToken ct) =>
        nodes.UpsertOnlineAsync(new SysNodeUpsert(connection.NodeId, connection.NodeType, null, null, connection.DeviceJson, "{}"), ct);

    /// <summary>读循环不占生命周期锁，重连关闭旧连接时同时解除阻塞读。</summary>
    private async Task ReadMessagesAsync(NodeConnection connection, IAsyncStreamReader<GrpcScheduler.NodeMessage> requestStream,
        CancellationToken cancellationToken)
    {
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
                AdminLog.NodeMessageFailed(logger, exception, connection.NodeId);
            }
        }
    }

    /// <summary>登记失败、正常断流和被替换共用出口。清理不能沿用已取消的请求令牌。</summary>
    private async Task DisconnectAsync(NodeConnection connection, NodeConnection? previous)
    {
        var nodeId = connection.NodeId;
        var lifecycle = transitions.For(nodeId);
        await lifecycle.WaitAsync(CancellationToken.None);
        try
        {
            // 注册表按引用移除，不能释放仍在执行下行写入的同步对象。
            registry.Unregister(connection);
            connection.Close();
            AdminLog.NodeDisconnected(logger, nodeId);
            if (!registry.TryGetConnection(nodeId, out var current))
            {
                await nodes.MarkOfflineAsync(nodeId, CancellationToken.None);
            }
            else if (ReferenceEquals(current, previous))
            {
                // 新流写过镜像却未完成确认。仅原连接仍在位才恢复，第三条流已接手时不能覆盖它。
                await WriteOnlineAsync(current, CancellationToken.None);
            }
        }
        catch (Exception exception)
        {
            AdminLog.NodeMirrorCleanupFailed(logger, exception, nodeId);
        }
        finally
        {
            lifecycle.Release();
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
