using System.Text.Json;
using KSpider.Crawler.Channel;
using KSpider.Crawler.Kernel;
using KSpider.Crawler.Repository;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Engine;

/// <summary>节点缺少实际目标主机时，只标记等待能力，不得触发来源冷却。</summary>
internal sealed class MissingHostException(string host) : Exception
{
    internal string Host { get; } = host;
}

/// <summary>只服务一次派发。按历史资源恢复请求，在许可内验证响应，失败主机留给本轮后续领取避让。</summary>
internal sealed class DetailFetcher(ChannelBindings bindings, HttpGateway gateway, RoundRepository repository,
    Dispatch task, HashSet<string> blocked)
{
    /// <summary>SQL 避让只是队列优化，最终仍须按实际解析的地址执行许可与节点能力检查。</summary>
    private async Task<byte[]> FetchAllowedAsync(Uri address, Action<byte[]> inspect,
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
            return await gateway.GetAsync(address, repository, task, ct, rule, inspect);
        }
        catch (HttpRequestException)
        {
            blocked.Add(address.Host);
            throw;
        }
    }

    /// <summary>重试时按发现页和资源快照解析，保留之前的详情格式及目标域名限制。</summary>
    internal async Task<(Uri Address, byte[] Raw)> FetchAsync(Resource source, CancellationToken ct)
    {
        if (source.RuleJson is null)
        {
            var (detail, validator) = bindings.Detail(source.Detail);
            var target = detail.GetAddress(source.Raw);
            var body = await FetchAllowedAsync(target, validator.ValidateDetail, ct);
            ct.ThrowIfCancellationRequested();
            return (target, body);
        }
        var rule = JsonSerializer.Deserialize<CrawlRule>(source.RuleJson, ChannelExecution.Json)
            ?? throw new InvalidOperationException("资源规则无效");
        new ChannelExecution(ChannelExecution.CurrentVersion, source.Source, source.Detail, source.Mode, rule).Validate();
        var address = bindings.Rules(source.Source).Resolve(source.Raw, rule);
        var raw = await FetchAllowedAsync(address, bytes =>
            bindings.Rules(source.Detail).ValidateAt(bytes, rule.DetailPath, address), ct, rule);
        ct.ThrowIfCancellationRequested();
        return (address, raw);
    }
}
