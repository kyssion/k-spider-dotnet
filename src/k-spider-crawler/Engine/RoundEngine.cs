using System.Text.Json;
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
        Exception? listFailure = null;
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
                var (list, parser) = bindings.List(round.Source, round.Detail);
                listHost = list.Address.Host;
                await DiscoverNativeAsync(round, list, parser, ct);
            }
        }
        catch (Exception ex) when (round.Mode == "skip" && listHost is not null && ex is HttpRequestException or InvalidDataException)
        {
            // 内置列表和规则列表切换后都可能遗留异域待办，成功回填不能遮蔽本次列表中断。
            listFailure = ex;
            blocked.Add(listHost);
        }

        await BackfillAsync(round, blocked, listFailure, ct);
    }

    /// <summary>领取只向前推进，始终沿用首条资源携带的截止时间。本轮内刚到期的退避留给下轮。</summary>
    private async Task BackfillAsync(ChannelRound round, HashSet<string> blocked, Exception? listFailure, CancellationToken ct)
    {
        var progress = new BackfillProgress(round.Limit, listFailure);
        var fetcher = new DetailFetcher(bindings, gateway, repository, round.Dispatch, blocked);
        var hosts = gateway.Hosts.Select(h => h.ToLowerInvariant()).ToArray();
        Resource? after = null;
        while (progress.CanTake)
        {
            ct.ThrowIfCancellationRequested();
            var source = await repository.TakeAsync(round, ct, after, hosts, bindings.Codes, [.. blocked]);
            if (source is null)
            {
                break;
            }
            after = source;
            progress.Record(await BackfillOneAsync(round.Dispatch, source, fetcher, ct));
        }
        progress.ThrowIfFailed();
    }

    /// <summary>仅在单条状态已落库后返回结果。取消、换代和存储故障必须立即终止整轮。</summary>
    private async Task<DetailOutcome> BackfillOneAsync(Dispatch task, Resource source, DetailFetcher fetcher, CancellationToken ct)
    {
        if (!bindings.Codes.Contains(source.Source) || !bindings.Codes.Contains(source.Detail))
        {
            await repository.DeferAsync(task, source, "", ct);
            return new(DetailDisposition.Deferred);
        }
        try
        {
            var (address, raw) = await fetcher.FetchAsync(source, ct);
            var saved = await repository.SaveDetailAsync(task, source, address, raw, ct);
            return new(saved ? DetailDisposition.Saved : DetailDisposition.Isolated);
        }
        catch (Exception ex) when (ex is MissingHostException or HttpRequestException or
            FormatException or JsonException or InvalidOperationException or InvalidDataException)
        {
            return await RecordDetailFailureAsync(task, source, ex, ct);
        }
    }

    /// <summary>区分缺能力、尚未发送和实际失败。只有登记本身也遇到存储故障时才合并诊断。</summary>
    private async Task<DetailOutcome> RecordDetailFailureAsync(Dispatch task, Resource source, Exception original,
        CancellationToken ct)
    {
        try
        {
            if (original is MissingHostException missing)
            {
                await repository.DeferAsync(task, source, missing.Host, ct);
                return new(DetailDisposition.Deferred);
            }

            // 主机故障留到批末报告。未发送的请求保留原排队位置，不消耗内容重试次数。
            var request = original as HttpRequestException;
            if (request is not null && SourceFailure.WasDeferred(request))
            {
                await repository.ReturnPendingAsync(task, source, ct);
                return new(DetailDisposition.Deferred, request);
            }

            // 旧快照损坏和单篇内容异常只计罚当前资源，不能套用新配置猜测地址。
            await repository.FailAsync(task, source, Describe(original), ct);
            return new(DetailDisposition.Failed, request);
        }
        catch (KDbException recording)
        {
            // 只知道登记事务的回滚结果，不能推断原请求已撤销。取消和派发失效沿用原分类。
            throw new KDbException("详情处理与状态登记均失败", new FailureRecordingException(original, recording));
        }
    }

    /// <summary>主机许可归还前完成解析。仅逐页记进度的路径报告失败页，整批写入时不推断失败位置。</summary>
    private async Task ReadPageAsync(ChannelRound round, Uri address, int? reportPage, Action<byte[]> inspect, CancellationToken ct)
    {
        var parsing = false;
        try
        {
            await gateway.GetAsync(address, repository, round.Dispatch, ct, round.Crawl, raw =>
            {
                parsing = true;
                inspect(raw);
            });
        }
        catch (Exception ex) when (reportPage is int page && ex is HttpRequestException or InvalidDataException)
        {
            await ReportInterruptionAsync(round.Dispatch, page, parsing ? "parse_error" : "read_error", ex, ct);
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
        await CommitPageAsync(round, parser.KeyPrefix, items, items.Count, progress, ct);
    }

    /// <summary>用新事务复核代次与已提交页。提交结果未知时不推断失败位置或重复提交。</summary>
    private async Task<int> CommitPageAsync(ChannelRound round, string prefix, IReadOnlyList<Listing> items,
        int discovered, PageProgress progress, CancellationToken ct)
    {
        try
        {
            return await repository.SaveListAsync(round, prefix, items, ct, discovered, progress);
        }
        catch (KDbException ex) when (!ct.IsCancellationRequested)
        {
            await ReportInterruptionAsync(round.Dispatch, progress.Number, ex.RolledBack ? "write_error" : "unknown", ex, ct);
            throw;
        }
    }

    /// <summary>补记独立复核派发归属。取消和换代直接退出，只有补记存储失败才需要合并两次诊断。</summary>
    private async Task ReportInterruptionAsync(Dispatch task, int page, string reason, Exception original, CancellationToken ct)
    {
        try
        {
            await repository.RecordFailedPageAsync(task, page, ct, reason);
        }
        catch (KDbException recording)
        {
            // 存储失效后追新也不能继续回填。补记事务的回滚不能证明原页提交失败。
            throw new KDbException("列表中断且进度补记失败", new FailureRecordingException(original, recording))
            {
                RolledBack = original is KDbException { RolledBack: true },
            };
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
            await CommitPageAsync(round, parser.KeyPrefix, entries, rows.Count, progress, ct);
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
                remaining -= await CommitPageAsync(round, parser.KeyPrefix, window.Rows, window.Discovered, progress, ct);
            }
            if (complete)
            {
                break;
            }
        }
        if (!skip)
        {
            await repository.SaveListAsync(round, parser.KeyPrefix, window.Rows, ct, window.Discovered);
        }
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
