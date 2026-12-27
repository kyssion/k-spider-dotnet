using System.Text.Json;
using System.Runtime.ExceptionServices;
using KSpider.Grpc.Execution;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;

namespace KSpider.Crawler.Engine;

/// <summary>一轮包含列表发现与有界回填。网络、解析、存储三个阶段均保留取消检查点。</summary>
internal sealed class RoundEngine(ChannelBindings bindings, HttpGateway gateway, RoundRepository repository)
{
    // 推迟的资源不消耗详情名额，单独设限避免一次派发扫完整个历史队列。
    private const int MaxDeferred = 32;

    /// <summary>以数据库剩余时间约束整轮。主动取消与派发到期必须向上层报告不同结果。</summary>
    internal async Task RunAsync(Dispatch task, CancellationToken ct)
    {
        var round = await repository.LoadAsync(task, ct);
        if (round.Remaining is not { } remaining)
        {
            await ExecuteAsync(round, ct);
            return;
        }
        if (remaining <= TimeSpan.Zero)
        {
            throw new DispatchLostException();
        }
        // 连接中断期间 admin 无法下发取消。只使用数据库算出的剩余时长，不比较两台机器的时钟。
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(remaining);
        try
        {
            await ExecuteAsync(round, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            // 整轮到期交还 admin 终结，不能记作来源失败。
            throw new DispatchLostException();
        }
    }

    private async Task ExecuteAsync(ChannelRound round, CancellationToken ct)
    {
        ExceptionDispatchInfo? listFailure = null;
        // 只在本次派发内避让不可用主机，跨轮仍由数据库许可判定等待期限。
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? listHost = null;
        try
        {
            if (round.Crawl is { } rule)
            {
                listHost = rule.Page(1).Host;
                await DiscoverAsync(round, rule, ct);
            }
            else
            {
                var (list, parser) = bindings.List(round);
                listHost = list.Address.Host;
                await DiscoverNativeAsync(round, list, parser, ct);
            }
        }
        catch (Exception ex) when (round.Mode == "skip" && listHost is not null && ex is HttpRequestException or InvalidDataException)
        {
            // 内置列表和规则列表切换后都可能遗留异域待办，成功回填不能遮蔽本次列表中断。
            listFailure = ExceptionDispatchInfo.Capture(ex);
            blocked.Add(listHost);
        }

        await BackfillAsync(round, blocked, listFailure, ct);
    }

    /// <summary>回填本轮和历史待办。批末优先报告列表中断，其次为首个主机故障、写入隔离和内容失败。</summary>
    private async Task BackfillAsync(ChannelRound round, HashSet<string> blocked,
        ExceptionDispatchInfo? firstFailure, CancellationToken ct)
    {
        var task = round.Dispatch;
        Resource? after = null;
        var incomplete = false;
        var isolated = false;
        var hosts = gateway.Hosts.Select(h => h.ToLowerInvariant()).ToArray();
        var deferred = 0;
        var attempted = 0;
        while (attempted < round.Limit && deferred < MaxDeferred)
        {
            ct.ThrowIfCancellationRequested();
            var source = await repository.TakeAsync(round, ct, after, hosts, bindings.Codes, [.. blocked]);
            if (source is null)
            {
                break;
            }

            // 只向前推进，即使某条记录在长任务中到达重试时间，也留给下一轮。
            after = source;
            if (!bindings.Codes.Contains(source.Source) || !bindings.Codes.Contains(source.Detail))
            {
                await repository.DeferAsync(task, source, "", ct);
                deferred++;
                continue;
            }
            try
            {
                var (address, raw) = await FetchDetailAsync(task, source, blocked, ct);
                if (!await repository.SaveDetailAsync(task, source, address, raw, ct))
                {
                    isolated = true;
                }
            }
            catch (HttpRequestException ex) when (SourceFailure.WasDeferred(ex))
            {
                await repository.ReturnPendingAsync(task, source, ct);
                firstFailure ??= ExceptionDispatchInfo.Capture(ex);
                deferred++;
                continue;
            }
            catch (MissingHostException ex)
            {
                await repository.DeferAsync(task, source, ex.Host, ct);
                deferred++;
                continue;
            }
            catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or InvalidDataException)
            {
                // 旧快照损坏和单篇内容异常只计罚当前资源，不能套用新配置猜测地址。
                await repository.FailAsync(task, source, Describe(ex), ct);
                incomplete = true;
            }
            catch (HttpRequestException ex)
            {
                // 本次请求已经发送，只计罚本条。后续仍可推进其他主机，批末保留原始失败原因。
                await repository.FailAsync(task, source, Describe(ex), ct);
                firstFailure ??= ExceptionDispatchInfo.Capture(ex);
            }
            // 只有推迟或归还待办才跳过计数。内容失败和写入隔离也消耗名额。
            attempted++;
        }
        firstFailure?.Throw();
        if (isolated)
        {
            throw new DetailWriteException();
        }
        if (incomplete)
        {
            throw new InvalidDataException("本轮存在未完成的详情");
        }
    }

    /// <summary>主机许可归还前完成解析。仅逐页记进度的路径报告失败页，整批写入时不推断失败位置。</summary>
    private async Task ReadPageAsync(ChannelRound round, Uri address, int? reportPage, Action<byte[]> inspect, CancellationToken ct)
    {
        var parsing = false;
        try
        {
            await gateway.GetAsync(address, ct, round.Crawl, repository, raw =>
            {
                parsing = true;
                inspect(raw);
            }, round.Dispatch);
        }
        catch (Exception ex) when (reportPage is int page && ex is HttpRequestException or InvalidDataException)
        {
            await repository.RecordFailedPageAsync(round.Dispatch, page, ct, parsing ? "parse_error" : "read_error");
            throw;
        }
    }

    /// <summary>内置列表只有一页。三种写入模式均保留首屏失败记录。</summary>
    private async Task DiscoverNativeAsync(ChannelRound round, IListEndpoint list, IListParser parser, CancellationToken ct)
    {
        IReadOnlyList<Listing> items = [];
        await ReadPageAsync(round, list.Address, 1, raw => items = parser.ReadList(raw), ct);
        ct.ThrowIfCancellationRequested();
        // 三种模式沿用原来的单页窗口，只有追新模式可以在列表受阻后继续回填。
        var progress = new PageProgress(1, round.Limit, items.Count >= ChannelRound.ScanLimit, true);
        await CommitPageAsync(round, list.KeyPrefix, items, items.Count, progress, ct);
    }

    /// <summary>用新事务复核代次与已提交页。提交结果未知时不推断失败位置或重复提交。</summary>
    private async Task<int> CommitPageAsync(ChannelRound round, string prefix, IReadOnlyList<Listing> items,
        int discovered, PageProgress progress, CancellationToken ct)
    {
        try
        {
            return progress.Inline
                ? await repository.SaveFlashAsync(round, items, discovered, progress, ct)
                : await repository.SaveListAsync(round, prefix, items, ct, discovered, progress);
        }
        catch (KDbException ex) when (!ct.IsCancellationRequested)
        {
            await repository.RecordFailedPageAsync(round.Dispatch, progress.Number, ct, ex.RolledBack ? "write_error" : "unknown");
            throw;
        }
    }

    /// <summary>一页快讯在主机许可内校验，在许可外原子落库。前页提交后才能请求下一页。</summary>
    private async Task DiscoverFlashAsync(ChannelRound round, CrawlRule rule, FlashParser parser, CancellationToken ct)
    {
        var cursor = round.LiveCursor;
        if (cursor == 0)
        {
            return;
        }
        var seen = new HashSet<Uri>();
        for (var page = cursor is null ? 1 : 2; page <= rule.MaxPages; page++)
        {
            var address = parser.Page(rule, page, cursor);
            List<Listing> rows = [];
            long? next = null;
            await ReadPageAsync(round, address, page, raw =>
            {
                (rows, next) = parser.ReadPage(raw, address, cursor);
                if (page == 1 && rows.Count == 0)
                {
                    throw new InvalidDataException("快讯首页没有有效记录");
                }
            }, ct);
            var complete = next is null || page == rule.MaxPages;
            // 页码型来源不保存游标。游标型来源用零标记窗口已完成，重派时不会再读首页。
            long? liveCursor = parser.UsesCursor ? (complete ? 0 : next) : null;
            var entries = rows.Where(row => seen.Add(row.Address)).ToList();
            var progress = new PageProgress(page, round.Limit, false, complete, liveCursor, Inline: true);
            await CommitPageAsync(round, "web", entries, rows.Count, progress, ct);
            if (complete)
            {
                break;
            }
            cursor = next;
        }
    }

    /// <summary>追新逐页提交，去重和预算覆盖整个派发。覆盖与追加保持原来的整批窗口。</summary>
    private async Task DiscoverAsync(ChannelRound round, CrawlRule rule, CancellationToken ct)
    {
        var parser = bindings.Rules(round.Source);
        bindings.Rules(round.Detail);
        if (parser is FlashParser flash)
        {
            await DiscoverFlashAsync(round, rule, flash, ct);
            return;
        }
        var prefix = round.Source == "stats.zxfb.list" ? "stats.zxfb" : "web";
        var skip = round.Mode == "skip";
        var remaining = rule.DiscoveryLimit ?? round.Limit;
        // 追新的保存名额由仓储扣除已有键后计算，不能用详情批量提前截断发现。
        var window = new DiscoveryWindow(parser, rule, batchLimit: skip ? null : round.Limit);
        for (var number = 1; number <= rule.MaxPages; number++)
        {
            var page = rule.Page(number);
            await ReadPageAsync(round, page, skip ? number : null, raw => window.ReadPage(raw, page, ct), ct);

            var complete = number == rule.MaxPages || window.ShouldStop;
            if (skip)
            {
                // 名额耗尽后仍核对后页未保存的新键，数据库已有行和跨页重复项不占名额。
                var progress = new PageProgress(number, remaining, window.Capped, complete);
                remaining -= await CommitPageAsync(round, prefix, window.Rows, window.Discovered, progress, ct);
            }
            if (complete)
            {
                break;
            }
        }
        if (!skip)
        {
            await repository.SaveListAsync(round, prefix, window.Rows, ct, window.Discovered);
        }
    }

    /// <summary>健康资源已继续提交，批末回报仍有单条写入受阻。</summary>
    internal sealed class DetailWriteException : Exception;

    private sealed class MissingHostException(string host) : Exception
    {
        internal string Host { get; } = host;
    }

    /// <summary>SQL 避让只是队列优化，最终仍须按实际解析的地址执行许可与节点能力检查。</summary>
    private async Task<byte[]> FetchAllowedAsync(Dispatch task, Uri address, HashSet<string> blocked, Action<byte[]> inspect,
        CancellationToken ct, CrawlRule? rule = null)
    {
        if (blocked.Contains(address.Host))
        {
            throw SourceFailure.Defer("本轮主机不可用");
        }
        if (!gateway.Hosts.Contains(address.Host))
        {
            throw new MissingHostException(address.Host);
        }
        try
        {
            return await gateway.GetAsync(address, ct, rule, repository, inspect, task);
        }
        catch (HttpRequestException)
        {
            blocked.Add(address.Host);
            throw;
        }
    }

    /// <summary>重试时按发现页和资源快照解析，保留之前的详情格式及目标域名限制。</summary>
    private async Task<(Uri Address, byte[] Raw)> FetchDetailAsync(Dispatch task, Resource source, HashSet<string> blocked, CancellationToken ct)
    {
        if (source.RuleJson is null)
        {
            var (detail, validator) = bindings.Detail(source.Detail);
            var target = detail.GetAddress(source.Raw);
            var body = await FetchAllowedAsync(task, target, blocked, validator.ValidateDetail, ct);
            ct.ThrowIfCancellationRequested();
            return (target, body);
        }
        var rule = JsonSerializer.Deserialize<CrawlRule>(source.RuleJson, ChannelExecution.Json)
            ?? throw new InvalidOperationException("资源规则无效");
        new ChannelExecution(ChannelExecution.CurrentVersion, source.Source, source.Detail, source.Mode, rule).Validate();
        var address = bindings.Rules(source.Source).Resolve(source.Raw, rule);
        var raw = await FetchAllowedAsync(task, address, blocked, bytes =>
            bindings.Rules(source.Detail).ValidateAt(bytes, rule.DetailPath, address), ct, rule);
        ct.ThrowIfCancellationRequested();
        return (address, raw);
    }

    /// <summary>对外错误只包含阶段和状态码，避免响应、请求参数或数据库连接信息进入日志。</summary>
    internal static string Describe(Exception ex) => ex switch
    {
        HttpRequestException request => SourceFailure.Describe(request),
        InvalidDataException => "页面缺失或内容无效",
        DetailWriteException => "本轮存在已隔离的详情写入故障",
        KDbException => "数据库操作失败",
        InvalidOperationException or FormatException or JsonException => "渠道、任务或适配器配置不可用",
        _ => "采集执行异常",
    };
}
