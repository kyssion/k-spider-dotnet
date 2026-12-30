using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using KSpider.Admin.Grpc;
using KSpider.Admin.Hosting;
using KSpider.Admin.Reconciliation;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.WebHosting;
using KSpider.Grpc.Execution;
using KSpider.Grpc.Scheduler;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;
using NodeClient = KSpider.Grpc.Scheduler.Scheduler.SchedulerClient;
using StreamCall = Grpc.Core.AsyncDuplexStreamingCall<KSpider.Grpc.Scheduler.NodeMessage, KSpider.Grpc.Scheduler.AdminMessage>;

namespace KSpider.Admin.Tests.Live;

/// <summary>真实 TLS 双向流和隔离 PostgreSQL。显式驱动对账，避免依赖后台 tick 时序。</summary>
[TestClass]
[TestCategory("Live")]
public sealed class NodeRecoveryLiveTests
{
    [TestMethod]
    public Task AuthenticatedStreamsRecoverAndRejectStaleOwnership() => WithServerAsync(async (app, connection, client, token, ct) =>
    {
        foreach (var secret in new[] { null, Guid.NewGuid().ToString("N") })
        {
            using var denied = client.Connect(secret is null ? null :
                new Metadata { { "authorization", "Bearer " + secret } }, cancellationToken: ct);
            var error = await Assert.ThrowsExactlyAsync<RpcException>(() => denied.ResponseStream.MoveNext(ct));
            Assert.AreEqual(StatusCode.Unauthenticated, error.StatusCode);
        }
        using (var bad = Open(client, token, ct))
        {
            await bad.RequestStream.WriteAsync(new NodeMessage { Heartbeat = new Heartbeat() }, ct);
            var error = await Assert.ThrowsExactlyAsync<RpcException>(() => bad.ResponseStream.MoveNext(ct));
            Assert.AreEqual(StatusCode.InvalidArgument, error.StatusCode);
        }

        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var nodes = app.Services.GetRequiredService<NodeConnectionRegistry>();
        using var first = Open(client, token, ct);
        using var second = Open(client, token, ct, "old");
        await RegisterAsync(first, a, nodes, ct);
        await RegisterAsync(second, b, nodes, ct);
        // 模拟前一进程崩溃后留下的在线行及已有墓碑。恢复与注册交错时以当前连接为准。
        var ghost = Guid.NewGuid();
        var tombstone = Guid.NewGuid();
        await ExecuteAsync(connection, $"""
            INSERT INTO sys_node(node_id,node_type,status,update_time)
            VALUES ('{ghost}', 'crawler','online','2020-01-01Z'),
                   ('{tombstone}', 'crawler','offline','2020-01-01Z')
            """, ct);
        var mirrors = app.Services.GetRequiredService<ISysNodeRepository>();
        using (var monitor = ActivatorUtilities.CreateInstance<NodeHealthMonitor>(app.Services))
        {
            await monitor.StartAsync(ct);
            await monitor.StopAsync(ct);
        }
        Assert.AreEqual("offline", (await mirrors.GetAsync(ghost, ct))!.Status);
        Assert.AreEqual(2020, (await mirrors.GetAsync(tombstone, ct))!.UpdateTime.Year);
        Assert.AreEqual("online", (await mirrors.GetAsync(a, ct))!.Status);
        Assert.AreEqual("online", (await mirrors.GetAsync(b, ct))!.Status);

        var probe = app.Services.GetRequiredService<IProbeService>();
        var pending = probe.ProbeAsync(a, 42, ct);
        var id = (await ReadAsync(first, ct)).ProbeRequest.RequestId;
        await second.RequestStream.WriteAsync(new NodeMessage { ProbeReply = new ProbeReply { RequestId = id, Alive = false } }, ct);
        // 后发的同流消息确认前一条错误应答已处理，避免依赖固定等待。
        await second.RequestStream.WriteAsync(new NodeMessage { Heartbeat = new Heartbeat { RunningTasks = 2 } }, ct);
        while (!nodes.TryGet(b, out var snapshot) || snapshot.RunningTasks != 2)
        {
            await Task.Delay(10, ct);
        }
        Assert.IsFalse(pending.IsCompleted);
        await first.RequestStream.WriteAsync(new NodeMessage { ProbeReply = new ProbeReply { RequestId = id, Alive = true } }, ct);
        Assert.IsTrue((await pending).Alive);

        // 保持流连接但不回复，探测必须自行超时且迟到应答不能影响后继请求。
        var timeout = probe.ProbeAsync(a, 43, ct);
        var missed = (await ReadAsync(first, ct)).ProbeRequest;
        Assert.AreEqual("43", missed.TaskId);
        var unknown = await timeout;
        Assert.IsFalse(unknown.Alive);
        Assert.IsFalse(unknown.NotHeld);
        var negative = probe.ProbeAsync(a, 44, ct);
        var check = (await ReadAsync(first, ct)).ProbeRequest;
        await first.RequestStream.WriteAsync(new NodeMessage { ProbeReply = new ProbeReply { RequestId = check.RequestId, Alive = false } }, ct);
        Assert.IsTrue((await negative).NotHeld);
        await first.RequestStream.WriteAsync(new NodeMessage { ProbeReply = new ProbeReply { RequestId = missed.RequestId, Alive = true } }, ct);

        var tasks = app.Services.GetRequiredService<IAdminTaskService>();
        var execution = ChannelExecution.FromChannel("stats.zxfb.list", "stats.zxfb.detail", "skip", "{}");
        var detail = new TaskDetail(1, RoundTypes.List, 1, Execution: execution);
        var task = await tasks.CreateForDispatchAsync(new TaskPlan(1, TaskTypes.ChannelRound, detail), a, ct);
        using var extra = JsonDocument.Parse(task.ExtraJson);
        var original = DispatchToken.From(extra.RootElement.GetProperty("dispatch_token").GetString());
        var dispatcher = app.Services.GetRequiredService<INodeDispatcher>();
        Assert.IsTrue(await dispatcher.DispatchAsync(a, new DispatchRequest(task.Id, task.TaskType, task.TaskDetailJson, original, execution), ct));
        Assert.AreEqual(original.Value, (await ReadAsync(first, ct)).TaskDispatch.DispatchToken);
        await ExecuteAsync(connection, "UPDATE sys_task SET status='running', update_time=now()-interval '1 hour'", ct);
        first.Dispose();
        while (nodes.TryGet(a, out _))
        {
            await Task.Delay(10, ct);
        }

        var reconciliation = app.Services.GetRequiredService<IReconciliationService>();
        await reconciliation.ReconcileStaleTasksAsync(ct);
        var dispatch = (await ReadAsync(second, ct)).TaskDispatch;
        Assert.AreEqual(task.Id.ToString(CultureInfo.InvariantCulture), dispatch.TaskId);
        Assert.AreEqual(task.TaskDetailJson, dispatch.TaskDetailJson);
        Assert.AreNotEqual(original.Value, dispatch.DispatchToken);
        Assert.IsFalse((await tasks.MarkPushedAsync(task.Id, original, ct)).Applied);
        var store = app.Services.GetRequiredService<ITaskRepository>();
        var moved = await store.GetAsync(task.Id, ct);
        Assert.AreEqual(b, moved!.NodeId);
        Assert.AreEqual("pushed", moved.Status);

        using var replacement = Open(client, token, ct);
        await RegisterAsync(replacement, b, nodes, ct);
        second.Dispose();
        await app.Services.GetRequiredService<StreamObserver>().Exited.Task.WaitAsync(ct);
        Assert.IsTrue(nodes.TryGetConnection(b, out var current));
        Assert.IsFalse(current.IsClosed);
        Assert.IsTrue((await tasks.TryCancelAsync(task.Id, "故障演练", ct)).Applied);
        var cancel = (await ReadAsync(replacement, ct)).TaskCancel;
        Assert.AreEqual(dispatch.DispatchToken, cancel.DispatchToken);
        Assert.AreEqual(dispatch.TaskId, cancel.TaskId);
        await reconciliation.RequeueNodeTasksAsync(b, ct);
        var late = await tasks.ObserveNodeResultAsync(task.Id, original, AdminTaskStatus.Success, ct);
        Assert.AreEqual(TaskTransitionOutcome.Conflict, late.Outcome);
        Assert.AreEqual("cancelled", (await store.GetAsync(task.Id, ct))!.Status);
        await using var mirror = new NpgsqlCommand("SELECT status FROM sys_node WHERE node_id=@id", connection);
        mirror.Parameters.AddWithValue("id", b);
        Assert.AreEqual("online", await mirror.ExecuteScalarAsync(ct));

        // 模拟独立重启 admin，节点仍持有流。等待客户端自行断开会耗尽托管停机时间。
        await app.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(8), ct);
        Assert.IsFalse(nodes.TryGetConnection(b, out _));
        Assert.AreEqual("offline", await mirror.ExecuteScalarAsync(ct));
    });

    /// <summary>在真实 gRPC 宿主中只拦截标记的应答，确保失败发生在写镜像之后、发布连接之前。</summary>
    private sealed class StreamObserver : Interceptor
    {
        internal TaskCompletionSource Sending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Reject { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Exited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task DuplexStreamingServerHandler<TRequest, TResponse>(
            IAsyncStreamReader<TRequest> requestStream, IServerStreamWriter<TResponse> responseStream,
            ServerCallContext context, DuplexStreamingServerMethod<TRequest, TResponse> continuation)
        {
            var tag = context.RequestHeaders.GetValue("test-stream");
            try
            {
                var writer = tag == "reject" ? new FailedAckWriter<TResponse>(this) : responseStream;
                await continuation(requestStream, writer, context);
            }
            finally
            {
                // 以服务端退出为准，客户端 Dispose 不能证明旧流的 finally 已执行。
                if (tag == "old")
                {
                    Exited.TrySetResult();
                }
            }
        }
    }

    private sealed class FailedAckWriter<T>(StreamObserver observer) : IServerStreamWriter<T> where T : class
    {
        public WriteOptions? WriteOptions { get; set; }

        public Task WriteAsync(T message) => WriteAsync(message, CancellationToken.None);

        public async Task WriteAsync(T message, CancellationToken cancellationToken)
        {
            Assert.IsTrue(message is AdminMessage { RegisterAck: not null });
            observer.Sending.TrySetResult();
            await observer.Reject.Task.WaitAsync(cancellationToken);
            throw new IOException("测试中断注册确认帧");
        }
    }

    /// <summary>在已有连接上验证无效首帧，不允许新请求先占用节点或改写在线镜像。</summary>
    [TestMethod]
    public Task InvalidRegistrationCannotReplaceLiveNode() => WithServerAsync(async (app, _, client, token, ct) =>
    {
        var registry = app.Services.GetRequiredService<NodeConnectionRegistry>();
        var mirrors = app.Services.GetRequiredService<ISysNodeRepository>();
        var id = Guid.NewGuid();
        using var owner = Open(client, token, ct);
        await RegisterAsync(owner, id, registry, ct);
        Assert.IsTrue(registry.TryGetConnection(id, out var current));
        var before = await mirrors.GetAsync(id, ct);
        var registration = new Register { NodeId = id.ToString(), NodeType = NodeTypes.Crawler };
        foreach (var candidate in new Register?[]
        {
            null,
            new() { NodeId = Guid.Empty.ToString(), NodeType = NodeTypes.Crawler },
            new() { NodeId = id.ToString(), NodeType = "invalid" },
            new() { NodeId = id.ToString(), NodeType = NodeTypes.Crawler, DeviceJson = "{" },
            new(registration) { AdapterCapabilities = new AdapterCapabilities { Codes = { "a", "a" } } },
        })
        {
            using var call = Open(client, token, ct);
            if (candidate is null)
            {
                await call.RequestStream.CompleteAsync();
            }
            else
            {
                await call.RequestStream.WriteAsync(new NodeMessage { Register = candidate }, ct);
            }
            var error = await Assert.ThrowsExactlyAsync<RpcException>(() => call.ResponseStream.MoveNext(ct));
            Assert.AreEqual(StatusCode.InvalidArgument, error.StatusCode);
            Assert.IsTrue(registry.TryGetConnection(id, out var active));
            Assert.AreSame(current, active);
        }
        Assert.AreEqual(before, await mirrors.GetAsync(id, ct));
        Assert.AreEqual(1, (await mirrors.ListAsync(ct)).Count);
    });

    /// <summary>首次登记失败要撤销在线状态，替换失败则保留旧连接的身份与设备信息。</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task FailedAckDoesNotPublishOrDisplaceOwner(bool reconnect) => WithServerAsync(async (app, _, client, token, ct) =>
    {
        var registry = app.Services.GetRequiredService<NodeConnectionRegistry>();
        var mirrors = app.Services.GetRequiredService<ISysNodeRepository>();
        var observer = app.Services.GetRequiredService<StreamObserver>();
        var id = Guid.NewGuid();
        using var owner = reconnect ? Open(client, token, ct) : null;
        if (owner is not null)
        {
            await RegisterAsync(owner, id, registry, ct);
        }
        registry.TryGetConnection(id, out var previous);
        using var failed = Open(client, token, ct, "reject");
        await failed.RequestStream.WriteAsync(new NodeMessage
        {
            Register = new Register { NodeId = id.ToString(), NodeType = NodeTypes.Process, DeviceJson = "{\"new\":true}" },
        }, ct);
        try
        {
            await observer.Sending.Task.WaitAsync(ct);
            Assert.AreEqual("online", (await mirrors.GetAsync(id, ct))!.Status);
            Assert.AreEqual(reconnect, registry.TryGetConnection(id, out var pending));
            Assert.AreSame(previous, pending);
        }
        finally
        {
            observer.Reject.TrySetResult();
        }
        Assert.IsFalse(await failed.ResponseStream.MoveNext(ct));
        var row = await mirrors.GetAsync(id, ct);
        Assert.AreEqual(reconnect ? "online" : "offline", row!.Status);
        Assert.AreEqual(reconnect, registry.TryGetConnection(id, out var after));
        Assert.AreSame(previous, after);
        if (reconnect)
        {
            Assert.AreEqual(NodeTypes.Crawler, row.NodeType);
            Assert.IsNull(row.DeviceJson);
        }

        // 再次登记并正常半关闭，证明没有遗留锁或旧连接。
        using var retry = Open(client, token, ct);
        await RegisterAsync(retry, id, registry, ct);
        await retry.RequestStream.CompleteAsync();
        Assert.IsFalse(await retry.ResponseStream.MoveNext(ct));
        Assert.IsFalse(registry.TryGet(id, out var offline));
        Assert.IsNull(offline);
        Assert.AreEqual("offline", (await mirrors.GetAsync(id, ct))!.Status);
    });

    private static StreamCall Open(NodeClient client, string token, CancellationToken ct, string? tag = null)
    {
        var headers = new Metadata { { "authorization", "Bearer " + token } };
        if (tag is not null)
        {
            headers.Add("test-stream", tag);
        }
        return client.Connect(headers, cancellationToken: ct);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>每个场景拥有独立证书、令牌、注册表和数据库，退出后再删除 schema。</summary>
    private static async Task WithServerAsync(Func<WebApplication, NpgsqlConnection, NodeClient, string, CancellationToken, Task> verify)
    {
        var source = Environment.GetEnvironmentVariable("K_SPIDER_LIVE_DB");
        if (string.IsNullOrWhiteSpace(source))
        {
            Assert.Inconclusive("需要有独立 schema 创建权限的 K_SPIDER_LIVE_DB");
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var schema = $"nodes_{Guid.NewGuid():N}";
        var db = new NpgsqlConnectionStringBuilder(source) { SearchPath = schema, Pooling = false };
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(ct);
        await ExecuteAsync(connection, $"CREATE SCHEMA {schema}", ct);
        try
        {
            foreach (var file in new[] { "001_business_tables.sql", "002_sys_tables.sql" })
            {
                await ExecuteAsync(connection, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", file), ct), ct);
            }
            await ExecuteAsync(connection, """
                INSERT INTO channel_category(name,path) VALUES ('统计局','统计局');
                INSERT INTO channel(category_id,channel_name,source_adapter,detail_adapter,write_mode)
                VALUES (1,'最新发布','stats.zxfb.list','stats.zxfb.detail','skip');
                """, ct);

            // 测试客户端只信任本次内存证书，生产客户端仍使用系统信任链。
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
            var token = Guid.NewGuid().ToString("N");
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration["Database:ConnectionString"] = db.ConnectionString;
            builder.Configuration["Admin:Grpc:NodeToken"] = token;
            builder.Configuration["Admin:Grpc:ProbeTimeoutSeconds"] = "1";
            builder.Configuration["Admin:Reconciliation:ProbeAttempts"] = "1";
            builder.Services.AddAdminServices(builder.Configuration);
            builder.Services.RemoveAll<IHostedService>();
            builder.Services.AddSingleton<StreamObserver>();
            builder.Services.AddGrpc(o => o.Interceptors.Add<StreamObserver>());
            builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, l =>
            {
                l.Protocols = HttpProtocols.Http2;
                l.UseHttps(certificate);
            }));
            await using var app = builder.Build();
            app.UseAdminPipeline().MapAdminEndpoints().MapSpaFallback();
            await app.StartAsync(ct);
            try
            {
                using var http = new HttpClient(new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert?.Thumbprint == certificate.Thumbprint,
                })
                {
                    BaseAddress = new Uri(app.Urls.Single()),
                    DefaultRequestVersion = HttpVersion.Version20,
                    DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
                };
                foreach (var path in new[] { "/api/health", "/api/overview", "/index.html", "/channels", "/kspider.scheduler.v1.Scheduler/Connect" })
                {
                    using var response = await http.GetAsync(path, ct);
                    Assert.AreEqual(HttpStatusCode.NotFound, response.StatusCode, path);
                }
                using var channel = GrpcChannel.ForAddress(http.BaseAddress, new GrpcChannelOptions { HttpClient = http });
                var client = new NodeClient(channel);
                await verify(app, connection, client, token, ct);
            }
            finally
            {
                if (!app.Lifetime.ApplicationStopped.IsCancellationRequested)
                {
                    await app.StopAsync(CancellationToken.None);
                }
            }
        }
        finally
        {
            await ExecuteAsync(connection, $"DROP SCHEMA {schema} CASCADE", CancellationToken.None);
        }
    }

    private static async Task<AdminMessage> ReadAsync(StreamCall call, CancellationToken ct)
    {
        Assert.IsTrue(await call.ResponseStream.MoveNext(ct));
        return call.ResponseStream.Current;
    }

    private static async Task RegisterAsync(StreamCall call, Guid id, NodeConnectionRegistry nodes, CancellationToken ct)
    {
        nodes.TryGetConnection(id, out var old);
        await call.RequestStream.WriteAsync(new NodeMessage
        {
            Register = new Register
            {
                NodeId = id.ToString(),
                NodeType = NodeTypes.Crawler,
                AdapterCapabilities = new AdapterCapabilities
                {
                    Codes = { "stats.zxfb.list", "stats.zxfb.detail" },
                    ExecutionVersion = 1,
                    AllowedHosts = { ChannelExecution.StatsHost },
                },
            },
        }, ct);
        Assert.AreEqual(id.ToString(), (await ReadAsync(call, ct)).RegisterAck.NodeId);
        while (!nodes.TryGetConnection(id, out var current) || current == old)
        {
            await Task.Delay(10, ct);
        }
        Assert.IsTrue(old is null || old.IsClosed);
    }
}
