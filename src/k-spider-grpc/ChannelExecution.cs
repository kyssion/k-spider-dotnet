using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace KSpider.Grpc.Execution;

/// <summary>任务 JSON 中的声明式规则。拒绝未知字段，避免拼错限制参数后悄悄使用默认值。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed partial record CrawlRule(
    string ListUrl, string ItemPath, string LinkPath, string DetailPath,
    string? LinkAttribute = null, string? DetailHost = null, string? PageUrl = null,
    int MaxPages = 1, int? BatchLimit = null, int TimeoutSeconds = 30, int IntervalMs = 1000, int? DiscoveryLimit = null)
{
    // 只接受有限的后代选择器和属性路径，不把表达式传给脚本或 XPath 引擎。
    [GeneratedRegex(@"\A(?:[a-zA-Z][a-zA-Z0-9-]*|[a-zA-Z0-9-]*[.#][a-zA-Z0-9_-]+)\z")]
    private static partial Regex Element();

    [GeneratedRegex(@"\A[a-zA-Z_][a-zA-Z0-9_:-]*\z")]
    private static partial Regex Attribute();

    [GeneratedRegex(@"\A[\p{L}\p{N}_-]+\z")]
    private static partial Regex Property();

    private static void CheckPath(string value, bool json, string field)
    {
        if (!string.IsNullOrWhiteSpace(value) && value.Length <= 256)
        {
            var parts = value.Split(json ? '.' : ' ');
            if (parts.Length <= 16 && (json
                ? parts.Skip(parts[0] == "$" ? 1 : 0).All(Property().IsMatch)
                : parts.All(Element().IsMatch)))
            {
                return;
            }
        }
        throw new FormatException($"{field}需要有效的{(json ? " JSON 点分路径" : " HTML 后代选择器")}");
    }

    /// <summary>允许列表中只能登记完整域名，不能登记 IP、通配符或本机名。</summary>
    public static bool IsDomain(string? name) =>
        name is { Length: <= 253 } && name.Contains('.') && !name.EndsWith('.') &&
        !name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
        name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-') &&
        Uri.CheckHostName(name) == UriHostNameType.Dns;

    /// <summary>入口、翻页和解析出的详情地址均须满足同一约束，部署允许列表由节点独立检查。</summary>
    public static bool IsPublicUrl(Uri address) =>
        address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort &&
        address.UserInfo.Length == 0 && IsDomain(address.Host) && address.AbsoluteUri.Length <= 4096;

    private static Uri ParseUrl(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 || value.Any(c => char.IsWhiteSpace(c) || c is '{' or '}' or '\\') ||
            !Uri.TryCreate(value, UriKind.Absolute, out var address) ||
            !IsPublicUrl(address) || address.Fragment.Length != 0)
        {
            throw new FormatException("请填写不含凭据、片段或非标准端口的公开 HTTPS 地址");
        }
        return address;
    }

    /// <summary>第一页保留完整入口。后续页只替换数字，不允许模板改变主机。</summary>
    public Uri Page(int number)
    {
        var first = ParseUrl(ListUrl);
        if (number == 1)
        {
            return first;
        }
        if (PageUrl is null || PageUrl.Length > 4096 || PageUrl.Split("{page}", StringSplitOptions.None).Length != 2)
        {
            throw new FormatException("多页采集需要且仅允许一个 {page} 占位符");
        }
        var page = ParseUrl(PageUrl.Replace("{page}", number.ToString(CultureInfo.InvariantCulture)));
        if (page.Host != first.Host)
        {
            throw new FormatException("分页地址必须与列表入口同站");
        }
        return page;
    }

    internal void Check(bool jsonList, bool jsonDetail, bool stats)
    {
        var host = Page(1).Host;
        if (DetailHost is not null && !IsDomain(DetailHost))
        {
            throw new FormatException("详情域名只填写完整主机名");
        }
        if (stats && (host != ChannelExecution.StatsHost ||
            !string.Equals(DetailHost ?? host, host, StringComparison.OrdinalIgnoreCase)))
        {
            throw new FormatException("统计局预设仅限国家统计局官网");
        }
        if (MaxPages is < 1 or > 20 || BatchLimit is < 1 or > 10000 || DiscoveryLimit is < 1 or > 10000 ||
            TimeoutSeconds is < 1 or > 30 || IntervalMs is < 1000 or > 60000)
        {
            throw new FormatException("页数应为 1–20，详情批量与列表保存上限均为 1–10000，超时 1–30 秒，间隔 1000–60000 毫秒");
        }
        if (MaxPages > 1 || PageUrl is not null)
        {
            // 比较两个不同页码，避免主机模板恰好仅在第二页与入口相同。
            Page(2);
            Page(3);
        }
        CheckPath(ItemPath, jsonList, "列表条目");
        if (jsonList || LinkPath != ".")
        {
            CheckPath(LinkPath, jsonList, "详情链接");
        }
        if (LinkAttribute is not null && (jsonList || LinkAttribute.Length > 64 || !Attribute().IsMatch(LinkAttribute)))
        {
            throw new FormatException("仅 HTML 列表可填写链接属性，例如 href");
        }
        CheckPath(DetailPath, jsonDetail, "详情正文");
    }
}

/// <summary>持久任务的执行契约。不携带渠道实体、无关扩展或节点本地配置。</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ChannelExecution(int Version, string SourceAdapter, string DetailAdapter, string WriteMode, CrawlRule? Crawl)
{
    /// <summary>能力注册与任务 JSON 共用版本号，旧客户端默认为零。</summary>
    public const int CurrentVersion = 1;

    /// <summary>旧版统计局适配器使用固定入口，同样需要节点允许。</summary>
    public const string StatsHost = "www.stats.gov.cn";

    /// <summary>跨进程的 JSONB 键使用小写下划线，拒绝重复配置。</summary>
    public static JsonSerializerOptions Json { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowDuplicateProperties = false,
    };

    /// <summary>保存与调度走同一入口，仅冻结采集所需字段。</summary>
    public static ChannelExecution FromChannel(string source, string detail, string mode, string extraJson)
    {
        using var extra = JsonDocument.Parse(extraJson, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (extra.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("扩展参数必须是 JSON 对象");
        }
        var rule = extra.RootElement.TryGetProperty("crawl", out var value)
            ? value.Deserialize<CrawlRule>(Json) ?? throw new FormatException("crawl 必须是采集规则对象")
            : null;
        var execution = new ChannelExecution(CurrentVersion, source, detail, mode, rule);
        execution.Validate();
        return execution;
    }

    /// <summary>读取持久快照时再次校验，不能把无效规则当成旧任务执行。</summary>
    public void Validate()
    {
        if (Version != CurrentVersion || string.IsNullOrWhiteSpace(SourceAdapter) ||
            string.IsNullOrWhiteSpace(DetailAdapter) || WriteMode is not ("skip" or "overwrite" or "append"))
        {
            throw new FormatException("执行版本、适配器或写入方式无效");
        }
        // 独立保存只对跳过存量的新键开放，避免把覆盖或追加的采样范围悄悄放大。
        if (Crawl?.DiscoveryLimit is not null && WriteMode != "skip")
        {
            throw new FormatException("列表保存上限仅适用于跳过重复");
        }
        // 列表全文只有一个固定窗口。配对编码将旧节点排除在外，禁止覆盖或另设会切断半页的预算。
        if (FlashRole(SourceAdapter) || FlashRole(DetailAdapter))
        {
            var cursor = SourceAdapter == "glh.live.list";
            const string live = "https://www.gelonghui.com/api/live-channels/all/lives/v4?category=all&liveId=";
            const string stock = "https://news.10jqka.com.cn/tapp/news/push/stock/?page=";
            const string suffix = "&pagesize=50&track=website&tag=";
            if (SourceAdapter is not ("glh.live.list" or "ths.flash.list") ||
                DetailAdapter != (cursor ? "glh.live.detail" : "ths.flash.detail") || WriteMode != "skip" ||
                Crawl is not { MaxPages: 2, DiscoveryLimit: null, LinkAttribute: null, DetailHost: null } ||
                Crawl.BatchLimit != (cursor ? 30 : 100) ||
                Crawl.ListUrl != (cursor ? live + "&limit=15" : stock + "1" + suffix) ||
                Crawl.PageUrl != (cursor ? live + "{page}&limit=15" : stock + "{page}" + suffix) ||
                Crawl.ItemPath != (cursor ? "$.result" : "$.data.list") ||
                Crawl.LinkPath != (cursor ? "route" : "url") || Crawl.DetailPath != (cursor ? "content" : "digest"))
            {
                throw new FormatException("快讯仅允许配套的固定双页预设与跳过重复模式");
            }
            Crawl.Check(true, true, false);
            return;
        }
        // 专用 JSON 编码在任一角色出现都要完整匹配，防止未知适配器的兼容路径放过错配。
        if (JsonPair(SourceAdapter) || JsonPair(DetailAdapter))
        {
            var wscn = SourceAdapter == "wscn.article.list";
            var list = wscn ? "https://api-one-wscn.awtmt.com/apiv1/content/articles?limit=30" :
                "https://np-listapi.eastmoney.com/comm/web/getNewsByColumns?client=web&biz=web_news_col&column=344&order=2&page_index=1&page_size=20&req_trace=1&fields=code,showTime,title,mediaName,summary,image,url,uniqueUrl,Np_dst";
            var host = wscn ? "api-one-wscn.awtmt.com" : "newsinfo.eastmoney.com";
            if (SourceAdapter is not ("wscn.article.list" or "eastmoney.news.list") ||
                DetailAdapter != (wscn ? "wscn.article.detail" : "eastmoney.news.detail") ||
                Crawl is not { MaxPages: 1, PageUrl: null, LinkAttribute: null } || Crawl.ListUrl != list ||
                Crawl.DetailHost != host || Crawl.ItemPath != (wscn ? "$.data.items" : "$.data.list") ||
                Crawl.LinkPath != (wscn ? "id" : "code") ||
                Crawl.DetailPath != (wscn ? "$.data.content" : "$.data.Art_Content"))
            {
                throw new FormatException("JSON 文章仅允许配套的预设入口、字段和详情主机");
            }
            Crawl.Check(true, true, false);
            return;
        }
        var stats = SourceAdapter == "stats.zxfb.list" && DetailAdapter == "stats.zxfb.detail";
        // 专用列表以新编码区分节点能力，不能让只懂通用选择器的旧节点接单。
        var newsHost = SourceAdapter switch
        {
            "csrc.news.list" => "www.csrc.gov.cn",
            "ths.today.list" => "news.10jqka.com.cn",
            _ => null,
        };
        if (newsHost is not null)
        {
            if (DetailAdapter != "web.html.detail" || Crawl is null || Crawl.Page(1).Host != newsHost ||
                !string.Equals(Crawl.DetailHost ?? newsHost, newsHost, StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException($"该列表仅允许 {newsHost} 同站 HTML 详情，需填写采集规则");
            }
            Crawl.Check(false, false, false);
            return;
        }
        if (DetailAdapter is "csrc.news.list" or "ths.today.list")
        {
            throw new FormatException("专用文章列表不能作为详情适配器");
        }
        var web = SourceAdapter is "web.html.list" or "web.json.list" &&
                  DetailAdapter is "web.html.detail" or "web.json.detail";
        if (!stats && !web && (Crawl is not null || SourceAdapter.StartsWith("web.", StringComparison.Ordinal) ||
            DetailAdapter.StartsWith("web.", StringComparison.Ordinal) ||
            SourceAdapter == "stats.zxfb.list" || DetailAdapter == "stats.zxfb.detail"))
        {
            throw new FormatException("请选择配套的列表和详情适配器");
        }
        if (web && Crawl is null)
        {
            throw new FormatException("通用适配器需要配置采集规则");
        }
        Crawl?.Check(SourceAdapter == "web.json.list", DetailAdapter == "web.json.detail", stats);
    }

    private static bool FlashRole(string code) =>
        code is "glh.live.list" or "glh.live.detail" or "ths.flash.list" or "ths.flash.detail";

    private static bool JsonPair(string code) =>
        code is "wscn.article.list" or "wscn.article.detail" or "eastmoney.news.list" or "eastmoney.news.detail";

    /// <summary>同一节点必须能拉取列表和详情。历史专用适配器没有声明式入口。</summary>
    public bool AllowsHosts(IReadOnlySet<string>? hosts)
    {
        if (Crawl is null)
        {
            return SourceAdapter != "stats.zxfb.list" || hosts?.Contains(StatsHost) == true;
        }
        var list = Crawl.Page(1).Host;
        return hosts is not null && hosts.Contains(list) && hosts.Contains(Crawl.DetailHost?.ToLowerInvariant() ?? list);
    }
}
