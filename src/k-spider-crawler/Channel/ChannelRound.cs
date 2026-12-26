using KSpider.Grpc.Execution;
using KSpider.Crawler.Adapter;
using KSpider.Crawler.Parser;
using KSpider.Crawler.Common;

namespace KSpider.Crawler.Channel;

/// <summary>节点身份与派发代次共同决定写入权，同一个任务重派不能共用旧凭据。</summary>
internal sealed record Dispatch(long Id, Guid Node, string Token);

/// <summary>取自持久任务和渠道的一次配置快照。重派后创建时间保持不变。</summary>
internal sealed record ChannelRound(Dispatch Dispatch, DateTime Created, long ChannelId, int Limit,
    string Source, string Detail, string Mode, CrawlRule? Crawl = null)
{
    /// <summary>发现阶段的硬上限同时用于截断和报告，不能随详情预算变化。</summary>
    internal const int ScanLimit = 10000;

    /// <summary>仅格隆汇同一任务的提交进度可恢复，零表示窗口完成。</summary>
    internal long? LiveCursor { get; init; }

    /// <summary>从数据库读出的剩余执行窗口。无时限快照的存量任务由 admin 兜底。</summary>
    internal TimeSpan? Remaining { get; init; }

    /// <summary>同一轮的所有条目共用任务窗口，重派不引入新的采样时间。</summary>
    internal string Key(string prefix, Uri address)
    {
        var window = Mode == "append"
            ? FormattableString.Invariant($"{Created.ToUniversalTime():yyyy-MM-ddTHH:mm:ss.ffffffZ}:{Dispatch.Id}")
            : null;
        return RecordKey.Create(prefix, ChannelId, address, window);
    }
}

/// <summary>按代码目录同时验证请求端点和解析器，避免错配时先写入不能回填的资源。</summary>
internal sealed class ChannelBindings(AdapterRegistry registry)
{
    internal string[] Codes { get; } = registry.Entries.Select(a => a.Code).ToArray();

    /// <summary>规则按列表、详情角色独立选择解析器，支持两页使用不同格式。</summary>
    internal RuleParser Rules(string code) =>
        Activator.CreateInstance(registry.Resolve(code).Parser) as RuleParser
        ?? throw new InvalidOperationException("适配器不支持声明式规则");

    internal (IListEndpoint Endpoint, IListParser Parser) List(ChannelRound round)
    {
        var binding = registry.Resolve(round.Source);
        if (Activator.CreateInstance(binding.Implementation) is not IListEndpoint endpoint ||
            endpoint.DetailCode != round.Detail || Activator.CreateInstance(binding.Parser) is not IListParser parser)
        {
            throw new InvalidOperationException("列表与详情适配器不匹配");
        }
        return (endpoint, parser);
    }

    internal (IDetailEndpoint Endpoint, IDetailParser Parser) Detail(string code)
    {
        var binding = registry.Resolve(code);
        if (Activator.CreateInstance(binding.Implementation) is not IDetailEndpoint endpoint ||
            Activator.CreateInstance(binding.Parser) is not IDetailParser parser)
        {
            throw new InvalidOperationException("缺少可执行的详情适配器");
        }
        return (endpoint, parser);
    }
}
