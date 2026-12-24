namespace KSpider;

/// <summary>领取、故障查询和恢复共用相同的版本判定。队列时间、内容重试和等待主机都不属于采集输入。</summary>
internal static class DetailInputs
{
    // 变长字段用 JSON 数组分隔，末尾摘要长度固定，避免拼接原文时产生歧义。
    internal const string Hash = "sha256(s.raw || sha256(convert_to(jsonb_build_array(s.record_key,s.adapter,s.detail_adapter,s.write_mode,s.extra->'crawl')::text,'UTF8')))";
    internal const string Current = "f.source_id=s.id AND s.exec_status<>'success' AND f.input_hash=" + Hash;
}
