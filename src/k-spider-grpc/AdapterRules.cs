namespace KSpider.Grpc.Execution;

/// <summary>保存渠道和读取任务共用的配对规则。只描述执行约束，不依赖节点上的解析实现。</summary>
internal static class AdapterRules
{
    internal const string StatsList = "stats.zxfb.list";
    private const string StatsDetail = "stats.zxfb.detail";
    private const string Live = "https://www.gelonghui.com/api/live-channels/all/lives/v4?category=all&liveId=";
    private const string Stock = "https://news.10jqka.com.cn/tapp/news/push/stock/?page=";
    private const string StockOptions = "&pagesize=50&track=website&tag=";

    // 快讯优先匹配，跨类型错配时仍报告原有的快讯约束。列表和详情编码从同一来源生成。
    private static readonly FixedPair[] Pairs =
    [
        new("glh.live", new CrawlRule(Live + "&limit=15", "$.result", "route", "content",
            PageUrl: Live + "{page}&limit=15", MaxPages: 2, BatchLimit: 30), Inline: true),
        new("ths.flash", new CrawlRule(Stock + "1" + StockOptions, "$.data.list", "url", "digest",
            PageUrl: Stock + "{page}" + StockOptions, MaxPages: 2, BatchLimit: 100), Inline: true),
        new("wscn.article", new CrawlRule("https://api-one-wscn.awtmt.com/apiv1/content/articles?limit=30",
            "$.data.items", "id", "$.data.content", DetailHost: "api-one-wscn.awtmt.com")),
        new("eastmoney.news", new CrawlRule(
            "https://np-listapi.eastmoney.com/comm/web/getNewsByColumns?client=web&biz=web_news_col&column=344&order=2&page_index=1&page_size=20&req_trace=1&fields=code,showTime,title,mediaName,summary,image,url,uniqueUrl,Np_dst",
            "$.data.list", "code", "$.data.Art_Content", DetailHost: "newsinfo.eastmoney.com")),
    ];

    private sealed record FixedPair(string Code, CrawlRule Template, bool Inline = false)
    {
        private readonly string _list = Code + ".list";
        private readonly string _detail = Code + ".detail";

        // 即使把专用编码填错角色，也不能落入无规则的旧适配器兼容路径。
        internal bool Owns(string adapter) => adapter == _list || adapter == _detail;

        internal void Validate(ChannelExecution execution)
        {
            if (execution.SourceAdapter != _list || execution.DetailAdapter != _detail ||
                execution.Crawl is not { } rule || (Inline && execution.WriteMode != "skip") || !Matches(rule))
            {
                throw new FormatException(Inline
                    ? "快讯仅允许配套的固定双页预设与跳过重复模式"
                    : "JSON 文章仅允许配套的预设入口、字段和详情主机");
            }
            rule.Check(jsonList: true, jsonDetail: true, stats: false);
        }

        // 两类都允许限速和超时调整。只有另行回填的文章可以独立配置两项预算。
        private bool Matches(CrawlRule rule) => rule == (Template with
        {
            TimeoutSeconds = rule.TimeoutSeconds,
            IntervalMs = rule.IntervalMs,
            BatchLimit = Inline ? Template.BatchLimit : rule.BatchLimit,
            DiscoveryLimit = Inline ? Template.DiscoveryLimit : rule.DiscoveryLimit,
        });
    }

    /// <summary>优先校验专用能力，防止只支持通用选择器的节点接收专用列表。</summary>
    internal static void Validate(ChannelExecution execution)
    {
        foreach (var pair in Pairs)
        {
            if (pair.Owns(execution.SourceAdapter) || pair.Owns(execution.DetailAdapter))
            {
                pair.Validate(execution);
                return;
            }
        }
        if (NewsHost(execution.SourceAdapter) is { } host)
        {
            if (execution.DetailAdapter != "web.html.detail" || execution.Crawl is not { } rule ||
                rule.Page(1).Host != host || !string.Equals(rule.DetailHost ?? host, host, StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException($"该列表仅允许 {host} 同站 HTML 详情，需填写采集规则");
            }
            rule.Check(jsonList: false, jsonDetail: false, stats: false);
            return;
        }
        if (NewsHost(execution.DetailAdapter) is not null)
        {
            throw new FormatException("专用文章列表不能作为详情适配器");
        }
        ValidateGeneral(execution.SourceAdapter, execution.DetailAdapter, execution.Crawl);
    }

    private static string? NewsHost(string adapter) => adapter switch
    {
        "csrc.news.list" => "www.csrc.gov.cn",
        "ths.today.list" => "news.10jqka.com.cn",
        _ => null,
    };

    private static void ValidateGeneral(string source, string detail, CrawlRule? rule)
    {
        if (source == StatsList && detail == StatsDetail)
        {
            // 历史统计局任务允许省略规则，使用节点内置入口。
            rule?.Check(jsonList: false, jsonDetail: false, stats: true);
            return;
        }
        if (source is "web.html.list" or "web.json.list" && detail is "web.html.detail" or "web.json.detail")
        {
            if (rule is null)
            {
                throw new FormatException("通用适配器需要配置采集规则");
            }
            rule.Check(source == "web.json.list", detail == "web.json.detail", stats: false);
            return;
        }
        // 节点只上报编码集合，无法识别反填的角色。两端都不是保留编码才允许旧节点自有的无规则配对。
        if (rule is not null || IsReserved(source) || IsReserved(detail))
        {
            throw new FormatException("请选择配套的列表和详情适配器");
        }
    }

    private static bool IsReserved(string adapter) =>
        adapter is StatsList or StatsDetail || adapter.StartsWith("web.", StringComparison.Ordinal);
}
