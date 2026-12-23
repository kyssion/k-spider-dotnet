using System.Threading.Channels;
using Grpc.Core;
using KSpider.Grpc.Scheduler;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KSpider.Crawler.Hosting;

/// <summary>唯一的长连接读写循环。首帧确认后才启动心跳与消费，连接重建不重启采集任务。</summary>
internal sealed partial class CrawlerWorker(Scheduler.SchedulerClient client, CrawlerRegistration registration,
    NodeJobs jobs, ILogger<CrawlerWorker> logger) : BackgroundService
{
    private static readonly int[] Backoff = [1, 2, 5, 10, 30];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var attempt = 0;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    // 只限制握手时间，确认后撤掉定时器，避免长连接被注册超时切断。
                    session.CancelAfter(TimeSpan.FromSeconds(15));
                    using var call = await registration.ConnectAsync(client, null, session.Token);
                    session.CancelAfter(Timeout.InfiniteTimeSpan);
                    attempt = 0;
                    Registered(logger, registration.NodeId);
                    await PumpAsync(call, session, stoppingToken);
                }
                catch (Exception ex) when (ex is RpcException or IOException or InvalidOperationException or OperationCanceledException)
                {
                    if (!stoppingToken.IsCancellationRequested)
                    {
                        Disconnected(logger, ex.GetType().Name);
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(Backoff[attempt]), stoppingToken);
                attempt = Math.Min(attempt + 1, Backoff.Length - 1);
            }
        }
        finally
        {
            await jobs.DrainAsync();
        }
    }

    private async Task PumpAsync(AsyncDuplexStreamingCall<NodeMessage, AdminMessage> call,
        CancellationTokenSource session, CancellationToken stopping)
    {
        // 单写端串行化上行。断线时关闭旧队列，避免把旧连接的探测回包发给新连接。
        var outgoing = System.Threading.Channels.Channel.CreateBounded<NodeMessage>(
            new BoundedChannelOptions(128) { SingleReader = true });
        var receive = ReceiveAsync(call.ResponseStream, outgoing.Writer, session.Token, stopping);
        var send = SendAsync(call.RequestStream, outgoing.Reader, session.Token);
        var heartbeats = HeartbeatAsync(outgoing.Writer, session.Token);
        await Task.WhenAny(receive, send, heartbeats);
        await session.CancelAsync();
        outgoing.Writer.TryComplete();
        await Task.WhenAll(receive, send, heartbeats);
    }

    private async Task ReceiveAsync(IAsyncStreamReader<AdminMessage> stream, ChannelWriter<NodeMessage> outgoing,
        CancellationToken ct, CancellationToken stopping)
    {
        await foreach (var message in stream.ReadAllAsync(ct))
        {
            if (message.TaskDispatch is { } dispatch)
            {
                jobs.Start(dispatch, outgoing, stopping);
            }
            else if (message.TaskCancel is { } cancel)
            {
                jobs.Cancel(cancel);
            }
            else if (message.ProbeRequest is { } probe)
            {
                await outgoing.WriteAsync(new NodeMessage
                {
                    ProbeReply = new ProbeReply { RequestId = probe.RequestId, Alive = jobs.Holds(probe.TaskId) },
                }, ct);
            }
        }
    }

    private async Task HeartbeatAsync(ChannelWriter<NodeMessage> outgoing, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            await outgoing.WriteAsync(new NodeMessage { Heartbeat = new Heartbeat { RunningTasks = jobs.Count } }, ct);
        }
        while (await timer.WaitForNextTickAsync(ct));
    }

    private static async Task SendAsync(IClientStreamWriter<NodeMessage> stream,
        ChannelReader<NodeMessage> outgoing, CancellationToken ct)
    {
        await foreach (var message in outgoing.ReadAllAsync(ct))
        {
            await stream.WriteAsync(message, ct);
        }
    }

    [LoggerMessage(3, LogLevel.Information, "采集节点 {Node} 已连接调度服务")]
    private static partial void Registered(ILogger logger, Guid node);

    [LoggerMessage(4, LogLevel.Warning, "调度连接中断，等待重连（{Reason}）")]
    private static partial void Disconnected(ILogger logger, string reason);
}
