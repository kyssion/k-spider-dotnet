using System.Text.Json;
using KSpider.Admin.Repository.Exceptions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Scheduler;
using KSpider.Admin.Tasks;
using KSpider.Admin.Tasks.Abstractions;
using KSpider.Admin.Tests.TestSupport;
using KSpider.Grpc.Execution;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>手动与定时入口共用真实的调度、建单和互斥逻辑，显式推进数据库时钟。</summary>
[TestClass]
public sealed class SchedulerLoopTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly ChannelRecord Channel = new(7, 1, "采集", "stats.zxfb.list", "stats.zxfb.detail", "skip",
        null, """{"enabled":true,"interval_seconds":60}""", "active", "{}", Start, Start);
    private readonly FakeChannelRepository _channels = new();
    private readonly FakeTaskRepository _tasks = new() { DatabaseUtcNow = Start };
    private readonly FakeNodeDirectory _nodes = new();
    private readonly FakeNodeDispatcher _dispatcher = new();
    private readonly ChannelRuntimeCache _runtime = new();

    /// <summary>手动与定时使用相同的执行快照，只有定时建单向仓储要求复核到期时间。</summary>
    [TestMethod]
    public void AdmissionPreservesExecutionAndDistinguishesScheduledInsert()
    {
        var options = Options.Create(new SchedulerOptions());
        var admission = new RoundAdmission(new TaskPlanner(options), new NodeSelector(options));
        var node = Node(1);
        var scheduled = admission.Evaluate(Channel, [node], scheduled: true);
        var manual = admission.Evaluate(Channel, [node], scheduled: false);
        Assert.IsInstanceOfType<RoundAdmission.Ready>(scheduled);
        Assert.IsInstanceOfType<RoundAdmission.Ready>(manual);
        var automaticPlan = ((RoundAdmission.Ready)scheduled).Plan;
        var manualPlan = ((RoundAdmission.Ready)manual).Plan;
        Assert.IsTrue(automaticPlan.Scheduled);
        Assert.IsFalse(manualPlan.Scheduled);
        Assert.AreEqual(Channel.UpdateTime, manualPlan.ChannelUpdatedAt);
        Assert.AreEqual(automaticPlan.DetailJson(), manualPlan.DetailJson());

        // 配置错误优先于无可用节点，不应引导操作员排查节点容量。
        var broken = Channel with { ExtraJson = "[]" };
        Assert.IsInstanceOfType<RoundAdmission.InvalidRule>(admission.Evaluate(broken, [], scheduled: false));
    }

    /// <summary>即使同一节点上报了两个编码，未登记的声明式组合和错用的保留角色也不能建单。</summary>
    [TestMethod]
    [DataRow("unknown.list", "unknown.detail", "thsFlash")]
    [DataRow("ths.today.list", "ths.flash.detail", "ths")]
    [DataRow("ths.flash.detail", "ths.flash.list", null)]
    [DataRow("stats.zxfb.detail", "stats.zxfb.list", null)]
    public async Task InvalidSourcePairNeverReachesDispatch(string source, string detail, string? preset)
    {
        using var loop = CreateLoop();
        _channels.Seed(Channel with
        {
            SourceAdapter = source,
            DetailAdapter = detail,
            ExtraJson = preset is null ? "{}" : PresetExtra(preset),
        });
        _nodes.Add(Node(1) with
        {
            AdapterCodes = new HashSet<string> { source, detail },
            AllowedHosts = new HashSet<string> { ChannelExecution.StatsHost, "news.10jqka.com.cn" },
        });

        await loop.ScanAsync(default);
        Assert.IsEmpty(_tasks.Tasks);
        var manual = await loop.RunChannelAsync(Channel.Id, default);
        Assert.IsNull(manual.TaskId);
        Assert.AreEqual("validation", manual.Error);
        Assert.IsEmpty(_tasks.Tasks);
        Assert.IsEmpty(_dispatcher.Dispatches);
        Assert.IsNull(_runtime.GetLastRun(Channel.Id));
    }

    /// <summary>同域来源不能跨节点凑齐能力。补齐同一连接后，下行与持久化使用相同的表单快照。</summary>
    [TestMethod]
    [DataRow("ths", "ths.today.list", "web.html.detail")]
    [DataRow("thsFlash", "ths.flash.list", "ths.flash.detail")]
    public async Task MatchingNodeReceivesFrozenSourcePair(string preset, string source, string detail)
    {
        using var loop = CreateLoop();
        var extra = PresetExtra(preset);
        _channels.Seed(Channel with { SourceAdapter = source, DetailAdapter = detail, ExtraJson = extra });
        var hosts = new HashSet<string> { "news.10jqka.com.cn" };
        _nodes.Add(Node(1) with { AdapterCodes = new HashSet<string> { source }, AllowedHosts = hosts });
        _nodes.Add(Node(2) with { AdapterCodes = new HashSet<string> { detail }, AllowedHosts = hosts });
        await loop.ScanAsync(default);
        Assert.IsNull((await loop.RunChannelAsync(Channel.Id, default)).TaskId);
        Assert.IsEmpty(_tasks.Tasks);
        Assert.IsEmpty(_dispatcher.Dispatches);

        _nodes.Add(Node(3) with { AdapterCodes = new HashSet<string> { source, detail }, AllowedHosts = hosts });
        await loop.ScanAsync(default);
        var task = _tasks.Tasks.Single();
        var request = _dispatcher.Dispatches.Single();
        Assert.AreEqual(Node(3).NodeId, task.NodeId);
        Assert.AreEqual(task.TaskDetailJson, request.TaskDetailJson);
        Assert.AreEqual(ChannelExecution.FromChannel(source, detail, "skip", extra), request.Execution);
        Assert.AreEqual(request.Execution, TaskDetail.ReadForDispatch(task.TaskDetailJson)?.Execution);
    }

    private static string PresetExtra(string name)
    {
        using var presets = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "news-presets.json")));
        return JsonSerializer.Serialize(new { crawl = presets.RootElement.GetProperty(name).GetProperty("rule") });
    }

    /// <summary>在定时写入尚未完成时发起手动请求，固定交错顺序，不依赖后台计时或碰运气并发。</summary>
    [TestMethod]
    public async Task ManualRequestDuringScheduledInsertCannotCreateASecondRound()
    {
        using var loop = CreateLoop();
        _nodes.Add(Node(1));
        Task<(long? TaskId, string? Error)>? manual = null;
        _tasks.OnInsert = (_, after) =>
        {
            if (after)
            {
                return;
            }
            // 只拦截第一次建单，防止锁失效时测试回调自身递归。
            _tasks.OnInsert = null;
            manual = loop.RunChannelAsync(Channel.Id, default);
        };

        await loop.ScanAsync(default);
        Assert.IsNotNull(manual);
        var result = await manual.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsNull(result.TaskId);
        Assert.AreEqual("该渠道已有未结束任务", result.Error);
        Assert.AreEqual("pushed", _tasks.Tasks.Single().Status);
        Assert.HasCount(1, _dispatcher.Dispatches);
    }

    /// <summary>定时下行中断时回执未知。宿主取消应向上传递，下一次扫描仍要尊重已经提交的在途任务。</summary>
    [TestMethod]
    public async Task ScheduledCancellationDuringDispatchKeepsOriginalAttempt()
    {
        using var loop = CreateLoop();
        using var stop = new CancellationTokenSource();
        _nodes.Add(Node(1));
        _dispatcher.BeforeDispatchReturns = async (_, _, ct) =>
        {
            await stop.CancelAsync();
            ct.ThrowIfCancellationRequested();
        };
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => loop.ScanAsync(stop.Token));
        Assert.AreEqual(stop.Token, error.CancellationToken);

        _dispatcher.BeforeDispatchReturns = null;
        _tasks.DatabaseUtcNow = Start.AddMinutes(2);
        await loop.ScanAsync(default);
        var packet = _dispatcher.Dispatches.Single();
        var stored = _tasks.Tasks.Single();
        Assert.AreEqual("pushing", stored.Status);
        Assert.AreEqual(packet.TaskId, stored.Id);
        Assert.AreEqual(packet.DispatchToken.Value, TaskDetail.ReadDispatchIdentity(stored.ExtraJson)?.DispatchToken);
        Assert.IsEmpty(_dispatcher.Cancels);
    }

    /// <summary>未到期只约束定时扫描。手动成功也重置下一轮起点，仍在途时两个入口都不能再建单。</summary>
    [TestMethod]
    public async Task ManualRunBypassesIntervalButStillOwnsTheRound()
    {
        using var loop = CreateLoop();
        _nodes.Add(Node(1));
        await loop.ScanAsync(default);
        var first = _tasks.Tasks.Single();
        _tasks.Seed(first with { Status = "success" });

        _tasks.DatabaseUtcNow = Start.AddSeconds(30);
        await loop.ScanAsync(default);
        Assert.HasCount(1, _tasks.Tasks);
        var manual = await loop.RunChannelAsync(Channel.Id, default);
        Assert.IsNotNull(manual.TaskId);
        Assert.AreEqual(new DateTimeOffset(Start.AddSeconds(30)), _runtime.GetLastRun(Channel.Id));

        _tasks.DatabaseUtcNow = Start.AddSeconds(90);
        await loop.ScanAsync(default);
        var duplicate = await loop.RunChannelAsync(Channel.Id, default);
        Assert.IsNull(duplicate.TaskId);
        Assert.AreEqual("该渠道已有未结束任务", duplicate.Error);
        Assert.HasCount(2, _tasks.Tasks);
        Assert.HasCount(2, _dispatcher.Dispatches);
    }

    /// <summary>手动失败不能覆盖上次定时观察。仅定时扫描更新原因，计划关闭后清除旧等待。</summary>
    [TestMethod]
    public async Task OnlyScheduledSelectionReportsNodeWaits()
    {
        using var loop = CreateLoop();
        await loop.ScanAsync(default);
        Assert.AreEqual("无在线采集节点", _runtime.GetWait(Channel.Id));

        _nodes.Add(Node(1) with { ExecutionVersion = 0 });
        var incompatible = await loop.RunChannelAsync(Channel.Id, default);
        Assert.AreEqual("没有匹配的在线节点，请检查适配器和允许域名", incompatible.Error);
        Assert.AreEqual("无在线采集节点", _runtime.GetWait(Channel.Id));
        await loop.ScanAsync(default);
        Assert.AreEqual("在线节点能力不符，请核对适配器、执行版本和允许域名", _runtime.GetWait(Channel.Id));

        _nodes.Add(Node(1) with { RunningTasks = 1 });
        var full = await loop.RunChannelAsync(Channel.Id, default);
        Assert.AreEqual("匹配节点已满，请稍后重试", full.Error);
        await loop.ScanAsync(default);
        Assert.AreEqual("匹配节点已满载", _runtime.GetWait(Channel.Id));
        _channels.Seed(Channel with { ScheduleJson = "{}" });
        await loop.ScanAsync(default);
        Assert.IsNull(_runtime.GetWait(Channel.Id));
        Assert.IsNull(_runtime.GetLastRun(Channel.Id));
        Assert.IsEmpty(_tasks.Tasks);
    }

    /// <summary>数据库确认满载才可换点。所有候选都拒绝时不推进进度，下一次扫描仍能立刻建单。</summary>
    [TestMethod]
    public async Task ConfirmedFullRetriesOnlyRemainingCompatibleNodes()
    {
        using var loop = CreateLoop();
        _nodes.Add(Node(1));
        _nodes.Add(Node(2));
        _nodes.Add(Node(3) with { ExecutionVersion = 0 });
        var attempts = 0;
        _tasks.OnInsert = (_, after) =>
        {
            if (!after && ++attempts <= 3)
            {
                throw new NodeFullException();
            }
        };
        await loop.ScanAsync(default);
        Assert.AreEqual(2, attempts);
        Assert.AreEqual("匹配节点已满载", _runtime.GetWait(Channel.Id));
        Assert.IsNull(_runtime.GetLastRun(Channel.Id));
        Assert.IsEmpty(_tasks.Tasks);

        await loop.ScanAsync(default);
        Assert.AreEqual(4, attempts);
        Assert.AreEqual(Node(2).NodeId, _tasks.Tasks.Single().NodeId);
        Assert.HasCount(1, _dispatcher.Dispatches);
        Assert.IsNull(_runtime.GetWait(Channel.Id));
    }

    /// <summary>建单已提交却未收到回执时不能换点。即使历史行随后被清理，持久化进度仍约束到期时间。</summary>
    [TestMethod]
    public async Task LostReceiptRecoversProgressBeforeCheckingDueTime()
    {
        using var loop = CreateLoop();
        _nodes.Add(Node(1));
        _nodes.Add(Node(2));
        _tasks.OnInsert = (_, after) =>
        {
            if (after)
            {
                throw new KDbException("回执中断", new IOException());
            }
        };
        await Assert.ThrowsExactlyAsync<KDbException>(() => loop.RunChannelAsync(Channel.Id, default));
        var task = _tasks.Tasks.Single();
        Assert.IsEmpty(_dispatcher.Dispatches);
        Assert.IsNull(_runtime.GetLastRun(Channel.Id));

        _tasks.OnInsert = null;
        _tasks.Seed(task with { Status = "success" });
        Assert.AreEqual(1, await _tasks.DeleteTerminalOlderThanAsync(Start.AddDays(1), 1, default));
        _tasks.DatabaseUtcNow = Start.AddSeconds(59);
        await loop.ScanAsync(default);
        Assert.AreEqual(new DateTimeOffset(Start), _runtime.GetLastRun(Channel.Id));
        Assert.IsEmpty(_tasks.Tasks);
        _tasks.DatabaseUtcNow = Start.AddSeconds(60);
        await loop.ScanAsync(default);
        Assert.AreEqual(Start.AddSeconds(60), _tasks.Tasks.Single().CreateTime);
        Assert.HasCount(1, _dispatcher.Dispatches);
    }

    /// <summary>每次测试独立维护容量为一的节点和互斥映射，不启动后台计时器。</summary>
    private SchedulerLoop CreateLoop()
    {
        _channels.Seed(Channel);
        var guard = new ChannelRoundGuard(NullLogger<ChannelRoundGuard>.Instance);
        var admin = new AdminTaskService(_tasks, _dispatcher, [guard], NullLogger<AdminTaskService>.Instance);
        var options = Options.Create(new SchedulerOptions { MaxInFlightPerNode = 1 });
        return new SchedulerLoop(_channels, _tasks, admin, _nodes, _dispatcher, guard, _runtime,
            new ChannelScheduleEvaluator(), new TaskPlanner(options), new NodeSelector(options), options,
            NullLogger<SchedulerLoop>.Instance);
    }

    /// <summary>同负载时按稳定编号选点，能力均匹配当前渠道。</summary>
    private static NodeSnapshot Node(int id) => new(new Guid(id, 0, 0, new byte[8]), NodeTypes.Crawler, 0,
        new DateTimeOffset(Start), new HashSet<string> { Channel.SourceAdapter, Channel.DetailAdapter },
        1, new HashSet<string> { ChannelExecution.StatsHost });
}
