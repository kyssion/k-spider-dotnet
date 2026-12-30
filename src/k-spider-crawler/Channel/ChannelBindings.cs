using KSpider.Crawler.Adapter;
using KSpider.Crawler.Parser;

namespace KSpider.Crawler.Channel;

/// <summary>按代码目录同时验证请求端点和解析器，避免错配时先写入不能回填的资源。</summary>
internal sealed class ChannelBindings(AdapterRegistry registry)
{
    /// <summary>领取和回填共用同一份节点能力目录，不能用本轮渠道配置替代历史编码。</summary>
    internal string[] Codes { get; } = registry.Entries.Select(a => a.Code).ToArray();

    /// <summary>规则按列表、详情角色独立选择解析器，支持两页使用不同格式。</summary>
    internal RuleParser Rules(string code) =>
        Activator.CreateInstance(registry.Resolve(code).Parser) as RuleParser
        ?? throw new InvalidOperationException("适配器不支持声明式规则");

    /// <summary>内置入口仅校验两个角色的编码，实例创建无需访问派发身份和轮次进度。</summary>
    internal (IListEndpoint Endpoint, IListParser Parser) List(string source, string detail)
    {
        var binding = registry.Resolve(source);
        if (Activator.CreateInstance(binding.Implementation) is not IListEndpoint endpoint ||
            endpoint.DetailCode != detail || Activator.CreateInstance(binding.Parser) is not IListParser parser)
        {
            throw new InvalidOperationException("列表与详情适配器不匹配");
        }
        return (endpoint, parser);
    }

    /// <summary>按资源快照创建详情端点与验证器，不在多个并发请求之间共享解析状态。</summary>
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
