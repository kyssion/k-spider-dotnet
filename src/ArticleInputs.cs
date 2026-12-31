using LinqToDB.Data;

namespace KSpider;

/// <summary>HTML 共用详情编码，专用 JSON 按来源配对，快讯直接读取已保存的列表条目。</summary>
internal enum ArticleFormat { Html, Json, Inline }

/// <summary>加工与查询共同编译的输入判据。来源映射、版本升级和可加工条件只维护一份。</summary>
internal static class ArticleInputs
{
    internal sealed record Parser(string Host, string Code, int Version, ArticleFormat Format);

    // 同一主机可以有多种输入。预筛、完整匹配和加工分派都从此处取得格式。
    internal static readonly Parser[] Parsers =
    [
        new("www.stats.gov.cn", "stats.zxfb", 2, ArticleFormat.Html),
        new("finance.sina.com.cn", "sina.finance", 3, ArticleFormat.Html),
        new("www.nbd.com.cn", "nbd.news", 2, ArticleFormat.Html),
        new("www.csrc.gov.cn", "csrc.news", 2, ArticleFormat.Html),
        new("news.10jqka.com.cn", "ths.today", 2, ArticleFormat.Html),
        new("api-one-wscn.awtmt.com", "wscn.article", 1, ArticleFormat.Json),
        new("www.gelonghui.com", "glh.live", 1, ArticleFormat.Inline),
        new("news.10jqka.com.cn", "ths.flash", 1, ArticleFormat.Inline),
        new("newsinfo.eastmoney.com", "eastmoney.news", 1, ArticleFormat.Json),
    ];

    // 预筛和完整匹配必须从原地址提取同一段，不可用渠道配置或主机前缀代替。
    private const string Host = "split_part(d.fetch_url,'/',3)";
    internal const string SameSource = "a.input_update_time=d.update_time AND a.source_url=d.fetch_url";

    // 同花顺两种解析器共享主机。预筛和完整匹配都必须核对详情编码，防止换来源后误用旧结果。
    private static string MatchesAdapter(string codeColumn) => $"""
        CASE WHEN {codeColumn}=ANY(@specific::text[]) THEN d.adapter={codeColumn}||'.detail'
            ELSE d.adapter IN ('web.html.detail','stats.zxfb.detail') END
        """;

    internal static readonly string Join = $"""
        LEFT JOIN unnest(@hosts::text[],@codes::text[],@versions::int[]) AS p(host,code,version)
          ON d.exec_status='success' AND {MatchesAdapter("p.code")}
          AND {Host}=p.host
        """;

    internal const string Current = $"""
        ({SameSource}
            AND a.parser_code=p.code AND a.parser_version=p.version)
        """;

    // 先由调用方确认解析器匹配。外连接未命中文章时 Current 为 NULL，仍须视作待加工。
    internal const string MissingOrStale = $"({Current} IS NOT TRUE)";

    // 监控分别展示缺少当前结果与当前失败。选取加工候选和核对同版拒写隔离时还要考虑重试时刻。
    private const string RetryDue = "(a.status='failed' AND a.next_retry_at<=now())";
    internal const string NeedsAttempt = $"({MissingOrStale} OR {RetryDue})";

    // 只用于排除确定不必加工的行。同一主机可能有两个来源，先按已有编码找版本，再核对主机与适配器。
    // 未登记的主机留给完整匹配；不符合适配器或采集状态的行本就不参与增量。
    internal static readonly string NotDue = $"""
        ({SameSource} AND {RetryDue} IS NOT TRUE
            AND {MatchesAdapter("a.parser_code")}
            AND CASE a.parser_code
            {string.Join("\n", Enumerable.Range(1, Parsers.Length).Select(i => FormattableString.Invariant(
                $"WHEN (@codes::text[])[{i}] THEN {Host}=(@hosts::text[])[{i}] AND a.parser_version=(@versions::int[])[{i}]")))}
            ELSE false END)
        """;

    // 换版后旧暂停项不再阻塞增量。独立命令成功修复的同版结果也不再告警。
    internal static readonly string ActiveFault = $"""
        f.detail_id=d.id AND f.input_time=d.update_time AND f.parser_code=p.code AND f.parser_version=p.version
        AND {NeedsAttempt}
        """;

    internal static DataParameter[] Parameters() =>
    [
        new("hosts", Parsers.Select(p => p.Host).ToArray()),
        new("codes", Parsers.Select(p => p.Code).ToArray()),
        new("versions", Parsers.Select(p => p.Version).ToArray()),
        new("specific", Parsers.Where(p => p.Format != ArticleFormat.Html).Select(p => p.Code).ToArray()),
    ];
}
