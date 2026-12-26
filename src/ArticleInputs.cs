using LinqToDB.Data;

namespace KSpider;

/// <summary>加工与查询共同编译的输入判据。来源映射、版本升级和可加工条件只维护一份。</summary>
internal static class ArticleInputs
{
    internal static readonly (string Host, string Code, int Version)[] Parsers =
    [
        ("www.stats.gov.cn", "stats.zxfb", 2),
        ("finance.sina.com.cn", "sina.finance", 3),
        ("www.nbd.com.cn", "nbd.news", 2),
        ("www.csrc.gov.cn", "csrc.news", 2),
        ("news.10jqka.com.cn", "ths.today", 2),
        ("api-one-wscn.awtmt.com", "wscn.article", 1),
        ("www.gelonghui.com", "glh.live", 1),
        ("news.10jqka.com.cn", "ths.flash", 1),
        ("newsinfo.eastmoney.com", "eastmoney.news", 1),
    ];

    // 预筛和完整匹配必须从原地址提取同一段，不可用渠道配置或主机前缀代替。
    private const string Host = "split_part(d.fetch_url,'/',3)";
    internal const string SameSource = "a.input_update_time=d.update_time AND a.source_url=d.fetch_url";

    // 同花顺两种解析器共享主机。预筛和完整匹配都必须核对详情编码，防止换来源后误用旧结果。
    private const string Specific = "('wscn.article','eastmoney.news','glh.live','ths.flash')";
    private const string Html = "d.adapter IN ('web.html.detail','stats.zxfb.detail')";
    internal const string Join = $"""
        LEFT JOIN unnest(@hosts::text[],@codes::text[],@versions::int[]) AS p(host,code,version)
          ON d.exec_status='success' AND CASE WHEN p.code IN {Specific}
              THEN d.adapter=p.code||'.detail' ELSE {Html} END
          AND {Host}=p.host
        """;

    internal const string Current = $"""
        ({SameSource}
            AND a.parser_code=p.code AND a.parser_version=p.version)
        """;

    // 只用于排除确定不必加工的行。同一主机可能有两个来源，先按已有编码找版本，再核对主机与适配器。
    // 未登记的主机留给完整匹配；不符合适配器或采集状态的行本就不参与增量。
    internal static readonly string NotDue = $"""
        ({SameSource} AND (a.next_retry_at IS NULL OR a.next_retry_at>now())
            AND CASE WHEN a.parser_code IN {Specific} THEN d.adapter=a.parser_code||'.detail' ELSE {Html} END
            AND CASE a.parser_code
            {string.Join("\n", Enumerable.Range(1, Parsers.Length).Select(i => FormattableString.Invariant(
                $"WHEN (@codes::text[])[{i}] THEN {Host}=(@hosts::text[])[{i}] AND a.parser_version=(@versions::int[])[{i}]")))}
            ELSE false END)
        """;

    // 换版后旧暂停项不再阻塞增量。独立命令成功修复的同版结果也不再告警。
    internal static readonly string ActiveFault = $"""
        f.detail_id=d.id AND f.input_time=d.update_time AND f.parser_code=p.code AND f.parser_version=p.version
        AND ({Current} IS NOT TRUE OR a.status='failed' AND a.next_retry_at<=now())
        """;

    internal static DataParameter[] Parameters() =>
    [
        new("hosts", Parsers.Select(p => p.Host).ToArray()),
        new("codes", Parsers.Select(p => p.Code).ToArray()),
        new("versions", Parsers.Select(p => p.Version).ToArray()),
    ];
}
