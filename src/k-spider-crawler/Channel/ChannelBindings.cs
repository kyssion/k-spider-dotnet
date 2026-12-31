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

    /// <summary>无规则旧资源由同一解析器还原地址并验证正文。列表可能复用该解析器，须先核对绑定角色。</summary>
    internal IDetailParser Detail(string code)
    {
        var binding = registry.Resolve(code);
        if (binding.Metadata.Type != "detail" || Activator.CreateInstance(binding.Parser) is not IDetailParser parser)
        {
            throw new InvalidOperationException("缺少可执行的详情适配器");
        }
        return parser;
    }
}
