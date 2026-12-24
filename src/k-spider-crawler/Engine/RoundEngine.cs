using System.Text.Json;
using System.Runtime.ExceptionServices;
using KSpider.Grpc.Execution;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;

namespace KSpider.Crawler.Engine;

/// <summary>一轮包含列表发现与有界回填。网络、解析、存储三个阶段均保留取消检查点。</summary>
internal sealed class RoundEngine(ChannelBindings bindings, HttpGateway gateway, RoundRepository repository)
{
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
        var task = round.Dispatch;
        ExceptionDispatchInfo? listFailure = null;
        string? blockedHost = null;
        if (round.Crawl is { } rule)
        {
            try
            {
                await DiscoverAsync(round, rule, ct);
            }
            catch (Exception ex) when (round.Mode == "skip" && ex is HttpRequestException or InvalidDataException)
            {
                // 列表失败仍可补齐其他主机的合规待办，不能以成功回填遮蔽列表中断。
                listFailure = ExceptionDispatchInfo.Capture(ex);
                blockedHost = rule.Page(1).Host;
            }
        }
        else
        {
            var (list, parser) = bindings.List(round);
            var page = await gateway.GetAsync(list.Address, ct, store: repository);
            ct.ThrowIfCancellationRequested();
            await repository.SaveListAsync(round, list.KeyPrefix, parser.ReadList(page), ct);
        }

        // 存量待办也参与回填，避免列表滚动后丢失上轮中断的资源。
        Resource? after = null;
        var incomplete = false;
        var isolated = false;
        var hosts = gateway.Hosts.Select(h => h.ToLowerInvariant()).ToArray();
        var deferred = 0;
        // 不兼容资源不占本轮详情名额。为一次性切换大量历史来源设置额外扫描预算。
        for (var index = 0; index < round.Limit && deferred < 32;)
        {
            ct.ThrowIfCancellationRequested();
            var source = await repository.TakeAsync(round, ct, after, hosts, bindings.Codes);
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
            index++;
            try
            {
                var (address, raw) = await FetchDetailAsync(source, blockedHost, ct);
                if (!await repository.SaveDetailAsync(task, source, address, raw, ct))
                {
                    isolated = true;
                }
            }
            catch (HttpRequestException ex) when (SourceFailure.WasDeferred(ex))
            {
                await repository.ReturnPendingAsync(task, source, ct);
                if (listFailure is null)
                {
                    throw;
                }
                index--;
                deferred++;
            }
            catch (MissingHostException ex)
            {
                await repository.DeferAsync(task, source, ex.Host, ct);
                index--;
                deferred++;
            }
            catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
            {
                // 旧资源规则损坏只影响该行，禁止套用新配置猜测地址。
                await repository.FailAsync(task, source, Describe(ex), ct);
                incomplete = true;
            }
            catch (InvalidDataException ex)
            {
                // 单条内容异常不阻塞后续稿件，批末仍向调度服务报告本轮未全部完成。
                await repository.FailAsync(task, source, Describe(ex), ct);
                incomplete = true;
            }
            catch (HttpRequestException ex)
            {
                // 主机级错误需要立即停止，不为同批未发出的请求记失败。
                await repository.FailAsync(task, source, Describe(ex), ct);
                throw;
            }
        }
        listFailure?.Throw();
        if (isolated)
        {
            throw new DetailWriteException();
        }
        if (incomplete)
        {
            throw new InvalidDataException("本轮存在未完成的详情");
        }
    }

    /// <summary>追新逐页提交，去重和预算覆盖整个派发。覆盖与追加保持原来的整批窗口。</summary>
    private async Task DiscoverAsync(ChannelRound round, CrawlRule rule, CancellationToken ct)
    {
        var parser = bindings.Rules(round.Source);
        bindings.Rules(round.Detail);
        var prefix = round.Source == "stats.zxfb.list" ? "stats.zxfb" : "web";
        var skip = round.Mode == "skip";
        var remaining = rule.DiscoveryLimit ?? round.Limit;
        var rows = new List<Listing>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var bytes = 0;
        var retained = 0;
        var discovered = 0;
        for (var number = 1; number <= rule.MaxPages; number++)
        {
            var page = rule.Page(number);
            var before = seen.Count;
            try
            {
                var raw = await gateway.GetAsync(page, ct, rule, repository);
                bytes += raw.Length;
                if (bytes > 32 * 1024 * 1024)
                {
                    throw new InvalidDataException("列表响应累计超限");
                }
                foreach (var row in parser.Read(raw, rule, page))
                {
                    ct.ThrowIfCancellationRequested();
                    discovered++;
                    if (!seen.Add(row.Address.AbsoluteUri))
                    {
                        continue;
                    }
                    // 嵌套 HTML 条目可能重复包含同一段页面，另行限制实际保留的字节数。
                    retained += row.Raw.Length;
                    if (retained > 32 * 1024 * 1024)
                    {
                        throw new InvalidDataException("列表条目累计超限");
                    }
                    rows.Add(row);
                    if (seen.Count == ChannelRound.ScanLimit || !skip && rows.Count == round.Limit)
                    {
                        break;
                    }
                }
                if (seen.Count == 0)
                {
                    throw new InvalidDataException("列表未发现允许的资源");
                }
            }
            catch (Exception ex) when (skip && ex is HttpRequestException or InvalidDataException)
            {
                await repository.RecordFailedPageAsync(round.Dispatch, number, ct);
                throw;
            }

            var capped = seen.Count == ChannelRound.ScanLimit;
            var complete = number == rule.MaxPages || seen.Count == before || capped;
            if (skip)
            {
                // 名额耗尽后仍核对后页未保存的新键，数据库已有行和跨页重复项不占名额。
                remaining -= await repository.SaveListAsync(round, prefix, rows, ct, discovered,
                    new PageProgress(number, remaining, capped, complete));
                rows.Clear();
                discovered = 0;
            }
            if (complete || !skip && rows.Count == round.Limit)
            {
                break;
            }
        }
        if (!skip)
        {
            await repository.SaveListAsync(round, prefix, rows, ct, discovered);
        }
    }

    /// <summary>健康资源已继续提交，批末回报仍有单条写入受阻。</summary>
    internal sealed class DetailWriteException : Exception;

    private sealed class MissingHostException(string host) : Exception
    {
        internal string Host { get; } = host;
    }

    private Task<byte[]> FetchAllowedAsync(Uri address, string? blockedHost, CancellationToken ct, CrawlRule? rule = null)
    {
        if (address.Host.Equals(blockedHost, StringComparison.OrdinalIgnoreCase))
        {
            throw SourceFailure.Defer("本轮列表主机不可用");
        }
        return gateway.Hosts.Contains(address.Host)
            ? gateway.GetAsync(address, ct, rule, repository) : throw new MissingHostException(address.Host);
    }

    /// <summary>重试时按发现页和资源快照解析，保留之前的详情格式及目标域名限制。</summary>
    private async Task<(Uri Address, byte[] Raw)> FetchDetailAsync(Resource source, string? blockedHost, CancellationToken ct)
    {
        if (source.RuleJson is null)
        {
            var (detail, validator) = bindings.Detail(source.Detail);
            var target = detail.GetAddress(source.Raw);
            var body = await FetchAllowedAsync(target, blockedHost, ct);
            ct.ThrowIfCancellationRequested();
            validator.ValidateDetail(body);
            return (target, body);
        }
        var rule = JsonSerializer.Deserialize<CrawlRule>(source.RuleJson, ChannelExecution.Json)
            ?? throw new InvalidOperationException("资源规则无效");
        new ChannelExecution(ChannelExecution.CurrentVersion, source.Source, source.Detail, source.Mode, rule).Validate();
        var address = bindings.Rules(source.Source).Resolve(source.Raw, rule);
        var raw = await FetchAllowedAsync(address, blockedHost, ct, rule);
        ct.ThrowIfCancellationRequested();
        bindings.Rules(source.Detail).Validate(raw, rule.DetailPath);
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
