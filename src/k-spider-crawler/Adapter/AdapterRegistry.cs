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

    /// <summary>先收集全部声明，再校验绑定。任一编码有误时禁止发布部分目录。</summary>
    public static AdapterRegistry Create(IEnumerable<Type> implementations)
    {
        ArgumentNullException.ThrowIfNull(implementations);
        var declarations = AdapterDeclarations.Collect(implementations);
        return new AdapterRegistry(declarations.Bind());
    }
}
