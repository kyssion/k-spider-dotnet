using System.Reflection;

namespace KSpider.Crawler.Adapter;

/// <summary>仅在单次扫描中收集声明。解析器与适配器分开索引，允许一个实现同时承担解析和适配角色。</summary>
internal sealed class AdapterDeclarations
{
    private readonly Dictionary<string, Type> _parsers = new(StringComparer.Ordinal);
    private readonly List<(Type Implementation, AdapterMetadata Metadata)> _adapters = [];

    private AdapterDeclarations() { }

    /// <summary>只遍历一次类型序列，不实例化来源。全部声明收集完毕后才能核对跨类型引用。</summary>
    internal static AdapterDeclarations Collect(IEnumerable<Type> implementations)
    {
        var declarations = new AdapterDeclarations();
        foreach (var type in implementations.Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters))
        {
            declarations.AddParser(type, type.GetCustomAttribute<CrawlerParserAttribute>());
            if (ReadAdapter(type) is { } adapter)
            {
                declarations._adapters.Add((type, Metadata(adapter)));
            }
        }
        return declarations;
    }

    private void AddParser(Type type, CrawlerParserAttribute? declaration)
    {
        var implements = typeof(ICrawlerParser).IsAssignableFrom(type);
        if (declaration is null && !implements)
        {
            return;
        }
        if (declaration is null || !implements)
        {
            throw new InvalidOperationException($"{type.Name} 的解析器声明与接口不匹配");
        }
        ValidateCode(declaration.Code, type);
        if (!_parsers.TryAdd(declaration.Code, type))
        {
            throw new InvalidOperationException($"解析器编码重复：{declaration.Code}");
        }
    }

    /// <summary>节点上报的能力集合没有角色，须先拒绝无角色、双角色与反填。无关类型不参与注册。</summary>
    private static CrawlerAdapterAttribute? ReadAdapter(Type type)
    {
        var declaration = type.GetCustomAttribute<CrawlerAdapterAttribute>();
        var source = typeof(ISourceAdapter).IsAssignableFrom(type);
        var detail = typeof(IDetailAdapter).IsAssignableFrom(type);
        if (declaration is null && !source && !detail)
        {
            return null;
        }
        if (declaration is null || source == detail || declaration.Type != (source ? AdapterType.Source : AdapterType.Detail))
        {
            throw new InvalidOperationException($"{type.Name} 的适配器声明与角色不匹配");
        }
        ValidateCode(declaration.Code, type);
        ValidateCode(declaration.ParserCode, type);
        if (string.IsNullOrWhiteSpace(declaration.Name))
        {
            throw new InvalidOperationException($"适配器 {declaration.Code} 缺少显示名称");
        }

        return declaration;
    }

    /// <summary>参数说明沿用已有的展示格式，空描述不写入占位文本。</summary>
    private static AdapterMetadata Metadata(CrawlerAdapterAttribute declaration)
    {
        var description = declaration.Description?.Trim();
        if (!string.IsNullOrWhiteSpace(declaration.ParameterHelp))
        {
            description = $"{description}\n\n参数说明\n{declaration.ParameterHelp.Trim()}".Trim();
        }
        return new AdapterMetadata(declaration.Code, declaration.Type == AdapterType.Source ? "source" : "detail",
            declaration.Name.Trim(), declaration.ParserCode, string.IsNullOrEmpty(description) ? null : description);
    }

    /// <summary>允许多个适配器复用解析器。只有所有引用可解析、编码不重复时，才返回完整绑定。</summary>
    internal Dictionary<string, AdapterBinding> Bind()
    {
        var bindings = new Dictionary<string, AdapterBinding>(StringComparer.Ordinal);
        foreach (var (type, metadata) in _adapters)
        {
            if (!_parsers.TryGetValue(metadata.ParserCode, out var parser))
            {
                throw new InvalidOperationException($"{metadata.Code} 引用的解析器不存在：{metadata.ParserCode}");
            }
            if (!bindings.TryAdd(metadata.Code, new AdapterBinding(metadata, type, parser)))
            {
                throw new InvalidOperationException($"适配器编码重复：{metadata.Code}");
            }
        }
        return bindings;
    }

    private static void ValidateCode(string code, Type owner)
    {
        if (string.IsNullOrWhiteSpace(code) || code != code.Trim() || code.Contains('\0'))
        {
            throw new InvalidOperationException($"{owner.Name} 的编码无效");
        }
    }
}
