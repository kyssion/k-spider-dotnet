using System.Collections.Frozen;
using System.Reflection;

namespace KSpider.Crawler.Adapter;

/// <summary>一次性校验整个构建的实现，再发布不可变快照；启动失败时不写入部分目录。</summary>
public sealed class AdapterRegistry
{
    private readonly FrozenDictionary<string, AdapterBinding> _bindings;

    private AdapterRegistry(Dictionary<string, AdapterBinding> bindings)
    {
        _bindings = bindings.ToFrozenDictionary(StringComparer.Ordinal);
        Entries = Array.AsReadOnly(bindings.Values.Select(item => item.Metadata)
            .OrderBy(item => item.Code, StringComparer.Ordinal).ToArray());
    }

    /// <summary>目录写入与节点注册共用同一排序，多个实例按相同顺序取得行锁。</summary>
    public IReadOnlyList<AdapterMetadata> Entries { get; }

    /// <summary>只接受当前构建明确声明的编码，禁止静默降级到其他来源。</summary>
    public AdapterBinding Resolve(string code) =>
        _bindings.TryGetValue(code, out var item)
            ? item
            : throw new InvalidOperationException($"当前节点未注册适配器 {code}");

    /// <summary>扫描指定程序集，避免把宿主、测试或外部加载的程序集当作生产适配器。</summary>
    public static AdapterRegistry Discover(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        return Create(assembly.GetTypes());
    }

    /// <summary>先索引解析器再解析适配器，不依赖反射返回顺序和实现的构造函数。</summary>
    public static AdapterRegistry Create(IEnumerable<Type> implementations)
    {
        ArgumentNullException.ThrowIfNull(implementations);
        var parsers = new Dictionary<string, Type>(StringComparer.Ordinal);
        var adapters = new List<(Type Implementation, CrawlerAdapterAttribute Declaration)>();
        foreach (var type in implementations.Where(t => t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters))
        {
            var parser = type.GetCustomAttribute<CrawlerParserAttribute>();
            var adapter = type.GetCustomAttribute<CrawlerAdapterAttribute>();
            if (parser is not null || typeof(ICrawlerParser).IsAssignableFrom(type))
            {
                if (parser is null || !typeof(ICrawlerParser).IsAssignableFrom(type))
                {
                    throw new InvalidOperationException($"{type.Name} 的解析器声明与接口不匹配");
                }

                ValidateCode(parser.Code, type);
                if (!parsers.TryAdd(parser.Code, type))
                {
                    throw new InvalidOperationException($"解析器编码重复：{parser.Code}");
                }
            }

            var source = typeof(ISourceAdapter).IsAssignableFrom(type);
            var detail = typeof(IDetailAdapter).IsAssignableFrom(type);
            if (adapter is null && !source && !detail)
            {
                continue;
            }

            if (adapter is null || source == detail || adapter.Type != (source ? AdapterType.Source : AdapterType.Detail))
            {
                throw new InvalidOperationException($"{type.Name} 的适配器声明与角色不匹配");
            }

            ValidateCode(adapter.Code, type);
            ValidateCode(adapter.ParserCode, type);
            if (string.IsNullOrWhiteSpace(adapter.Name))
            {
                throw new InvalidOperationException($"适配器 {adapter.Code} 缺少显示名称");
            }

            adapters.Add((type, adapter));
        }

        var bindings = new Dictionary<string, AdapterBinding>(StringComparer.Ordinal);
        foreach (var (type, declaration) in adapters)
        {
            if (!parsers.TryGetValue(declaration.ParserCode, out var parser))
            {
                throw new InvalidOperationException($"{declaration.Code} 引用的解析器不存在：{declaration.ParserCode}");
            }

            var description = declaration.Description?.Trim();
            if (!string.IsNullOrWhiteSpace(declaration.ParameterHelp))
            {
                description = $"{description}\n\n参数说明\n{declaration.ParameterHelp.Trim()}".Trim();
            }

            var metadata = new AdapterMetadata(declaration.Code,
                declaration.Type == AdapterType.Source ? "source" : "detail",
                declaration.Name.Trim(), declaration.ParserCode, string.IsNullOrEmpty(description) ? null : description);
            if (!bindings.TryAdd(metadata.Code, new AdapterBinding(metadata, type, parser)))
            {
                throw new InvalidOperationException($"适配器编码重复：{metadata.Code}");
            }
        }

        return new AdapterRegistry(bindings);
    }

    private static void ValidateCode(string code, Type owner)
    {
        if (string.IsNullOrWhiteSpace(code) || code != code.Trim() || code.Contains('\0'))
        {
            throw new InvalidOperationException($"{owner.Name} 的编码无效");
        }
    }
}
