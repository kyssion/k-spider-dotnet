using LinqToDB.Data;

namespace KSpider;

/// <summary>加工与查询共同编译的输入判据。来源映射、版本升级和可加工条件只维护一份。</summary>
internal static class ArticleInputs
{
    internal static readonly (string Host, string Code, int Version)[] Parsers =
    [
        ("www.stats.gov.cn", "stats.zxfb", 2),
        ("finance.sina.com.cn", "sina.finance", 2),
        ("www.nbd.com.cn", "nbd.news", 2),
        ("www.csrc.gov.cn", "csrc.news", 2),
        ("news.10jqka.com.cn", "ths.today", 2),
    ];

    // 保留未匹配的原文供重放扫描和统计。没有解析器时不能套用其他来源的成功结果。
    internal const string Join = """
        LEFT JOIN unnest(@hosts::text[],@codes::text[],@versions::int[]) AS p(host,code,version)
          ON d.exec_status='success' AND d.adapter IN ('web.html.detail','stats.zxfb.detail')
          AND split_part(d.fetch_url,'/',3)=p.host
        """;

    internal const string Current = """
        (a.input_update_time=d.update_time AND a.source_url=d.fetch_url
            AND a.parser_code=p.code AND a.parser_version=p.version)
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
