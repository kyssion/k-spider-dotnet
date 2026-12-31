namespace KSpider.Crawler.Adapter;

/// <summary>采集端独有的编码根。跨服务共用的文章和快讯编码仍由 JsonArticle 与 InlineFlash 提供。</summary>
internal static class CrawlerCodes
{
    internal const string Stats = "stats.zxfb";
    internal const string StatsParser = Stats + ".html";
    internal const string Html = "web.html";
    internal const string Json = "web.json";
    internal const string CsrcNews = "csrc.news";
    internal const string ThsToday = "ths.today";
}

/// <summary>适配器角色与数据库类型一一对应。零值保留用于识别遗漏配置。</summary>
public enum AdapterType
{
    /// <summary>拉取列表，发现资源。</summary>
    Source = 1,
    /// <summary>按资源获取具体内容。</summary>
    Detail = 2,
}

/// <summary>代码注册所需的静态信息，不在扫描阶段实例化抓取实现。</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CrawlerAdapterAttribute : Attribute
{
    /// <summary>渠道及历史记录引用的稳定编码。</summary>
    public required string Code { get; init; }

    /// <summary>角色必须与实现接口一致。</summary>
    public required AdapterType Type { get; init; }

    /// <summary>运营目录中的显示名称。</summary>
    public required string Name { get; init; }

    /// <summary>此实现绑定的最小解析器。</summary>
    public required string ParserCode { get; init; }

    /// <summary>适用场景，禁止携带凭据。</summary>
    public string? Description { get; init; }

    /// <summary>供渠道配置人员阅读的参数说明，只放公开的参数约定。</summary>
    public string? ParameterHelp { get; init; }
}

/// <summary>解析器独立登记，支持多个适配器复用同一实现。</summary>
/// <param name="code">由适配器引用的解析器编码。</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class CrawlerParserAttribute(string code) : Attribute
{
    /// <summary>在解析器命名空间内唯一。</summary>
    public string Code { get; } = code;
}

/// <summary>标记列表实现的注册角色，执行与翻页由引擎负责。</summary>
public interface ISourceAdapter;

/// <summary>标记详情实现的注册角色，列表即全文时复用列表编码。</summary>
public interface IDetailAdapter;

/// <summary>只绑定采集侧最小解析实现，业务解析由 process 承担。</summary>
public interface ICrawlerParser;

/// <summary>可持久化的目录元数据，避免将本地运行时类型写入数据库或协议。</summary>
public sealed record AdapterMetadata(string Code, string Type, string Name, string ParserCode, string? Description);

/// <summary>配对后的实现类型仅在本进程使用，供后续执行引擎解析。</summary>
public sealed record AdapterBinding(AdapterMetadata Metadata, Type Implementation, Type Parser);
