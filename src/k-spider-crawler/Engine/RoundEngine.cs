using System.Text.Json;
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
        if (round.Crawl is { } rule)
        {
            var (rows, discovered) = await DiscoverAsync(round, rule, ct);
            var prefix = round.Source == "stats.zxfb.list" ? "stats.zxfb" : "web";
            await repository.SaveListAsync(round, prefix, rows, ct, discovered);
        }
        else
        {
            var (list, parser) = bindings.List(round);
            var page = await gateway.GetAsync(list.Address, ct);
            ct.ThrowIfCancellationRequested();
            await repository.SaveListAsync(round, list.KeyPrefix, parser.ReadList(page), ct);
        }

        // 存量待办也参与回填，避免列表滚动后丢失上轮中断的资源。
        Resource? after = null;
        var incomplete = false;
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
                var (address, raw) = await FetchDetailAsync(source, ct);
                await repository.SaveDetailAsync(task, source, address, raw, ct);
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
        if (incomplete)
        {
            throw new InvalidDataException("本轮存在未完成的详情");
        }
    }

    /// <summary>统一按页面顺序去重。skip 需要先排除库内已有行，不能直接用批次上限截断发现列表。</summary>
    private async Task<(List<Listing> Rows, int Discovered)> DiscoverAsync(ChannelRound round, CrawlRule rule, CancellationToken ct)
    {
        var parser = bindings.Rules(round.Source);
        bindings.Rules(round.Detail);
        var rows = new List<Listing>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var bytes = 0;
        var retained = 0;
        var discovered = 0;
        for (var number = 1; number <= rule.MaxPages; number++)
        {
            var page = rule.Page(number);
            var raw = await gateway.GetAsync(page, ct, rule);
            bytes += raw.Length;
            if (bytes > 32 * 1024 * 1024)
            {
                throw new InvalidDataException("列表响应累计超限");
            }
            var before = rows.Count;
            foreach (var row in parser.Read(raw, rule, page))
            {
                ct.ThrowIfCancellationRequested();
                discovered++;
                if (seen.Add(row.Address.AbsoluteUri))
                {
                    // 嵌套 HTML 条目可能重复包含同一段页面，另行限制实际保留的字节数。
                    retained += row.Raw.Length;
                    if (retained > 32 * 1024 * 1024)
                    {
                        throw new InvalidDataException("列表条目累计超限");
                    }
                    rows.Add(row);
                    if (rows.Count == ChannelRound.ScanLimit || round.Mode != "skip" && rows.Count == round.Limit)
                    {
                        return (rows, discovered);
                    }
                }
            }
            if (rows.Count == before)
            {
                break;
            }
        }
        return rows.Count == 0 ? throw new InvalidDataException("列表未发现允许的资源") : (rows, discovered);
    }

    private sealed class MissingHostException(string host) : Exception
    {
        internal string Host { get; } = host;
    }

    private Task<byte[]> FetchAllowedAsync(Uri address, CancellationToken ct, CrawlRule? rule = null) =>
        gateway.Hosts.Contains(address.Host) ? gateway.GetAsync(address, ct, rule) : throw new MissingHostException(address.Host);

    /// <summary>重试时按发现页和资源快照解析，保留之前的详情格式及目标域名限制。</summary>
    private async Task<(Uri Address, byte[] Raw)> FetchDetailAsync(Resource source, CancellationToken ct)
    {
        if (source.RuleJson is null)
        {
            var (detail, validator) = bindings.Detail(source.Detail);
            var target = detail.GetAddress(source.Raw);
            var body = await FetchAllowedAsync(target, ct);
            ct.ThrowIfCancellationRequested();
            validator.ValidateDetail(body);
            return (target, body);
        }
        var rule = JsonSerializer.Deserialize<CrawlRule>(source.RuleJson, ChannelExecution.Json)
            ?? throw new InvalidOperationException("资源规则无效");
        new ChannelExecution(ChannelExecution.CurrentVersion, source.Source, source.Detail, source.Mode, rule).Validate();
        var address = bindings.Rules(source.Source).Resolve(source.Raw, rule);
        var raw = await FetchAllowedAsync(address, ct, rule);
        ct.ThrowIfCancellationRequested();
        bindings.Rules(source.Detail).Validate(raw, rule.DetailPath);
        return (address, raw);
    }

    /// <summary>对外错误只包含阶段和状态码，避免响应、请求参数或数据库连接信息进入日志。</summary>
    internal static string Describe(Exception ex) => ex switch
    {
        HttpRequestException request => SourceFailure.Describe(request),
        InvalidDataException => "页面缺失或内容无效",
        KDbException => "数据库操作失败",
        InvalidOperationException or FormatException or JsonException => "渠道、任务或适配器配置不可用",
        _ => "采集执行异常",
    };
}
