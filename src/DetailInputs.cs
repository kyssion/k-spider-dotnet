namespace KSpider;

/// <summary>领取、故障查询和恢复共用相同的版本判定。队列时间、内容重试和等待主机都不属于采集输入。</summary>
internal static class DetailInputs
{
    // 变长字段用 JSON 数组分隔，末尾摘要长度固定，避免拼接原文时产生歧义。
    internal const string Hash = "sha256(s.raw || sha256(convert_to(jsonb_build_array(s.record_key,s.adapter,s.detail_adapter,s.write_mode,s.extra->'crawl')::text,'UTF8')))";

    // 仅允许内部查询提供固定的截止时间表达式。比较失败返回 SQL NULL，不能把异常时间当成已经到期。
    internal static string RetryDue(string cutoff) => $$"""
        CASE WHEN s.exec_status<>'failed' OR NOT (s.extra ? 'next_retry_at') THEN true
          WHEN s.extra->>'next_retry_at' ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}[T ][0-9]{2}:[0-9]{2}'
          THEN jsonb_path_match_tz(to_jsonb(replace(s.extra->>'next_retry_at','Z','+00:00')),
            '$.datetime() <= $at.datetime()',jsonb_build_object('at',{{cutoff}}),true)
        END
        """;

    // 缺省兼容旧记录。先校验字符和有效位数，再用 bigint 判断下一次累加是否仍在 int 范围内。
    // 无效值返回 NULL。不能直接强转，SQL 优化器可能先求值再过滤。
    internal const string FailureCount = """
        CASE WHEN NOT (s.extra ? 'fail_count') THEN 0
          WHEN s.extra->>'fail_count' ~ '^[0-9]+$' AND length(ltrim(s.extra->>'fail_count','0'))<=10 THEN
            CASE WHEN (s.extra->>'fail_count')::bigint<2147483647 THEN (s.extra->>'fail_count')::int END
        END
        """;

    // 调度与本轮避让从同一快照推导实际主机，最终地址始终由网关校验。
    internal const string TargetHost = $"""
        lower(coalesce(s.extra->'crawl'->>'detail_host',substring(s.extra->'crawl'->>'list_url' from '(?i)^https://([^/:]+)'),
            CASE WHEN s.adapter='stats.zxfb.list' THEN '{Grpc.Execution.ChannelExecution.StatsHost}' ELSE '' END))
        """;

    internal const string QueueTime = "coalesce(s.retry_queued_at,s.pending_since,s.create_time)";

    // 建单偏好与实际领取共用可执行条件，主机许可仍由网关最终判断。
    internal static string Eligible(string cutoff) => $"""
        s.exec_status IN ('pending','running','failed') AND {QueueTime}<={cutoff}
        AND ({FailureCount}) IS NOT NULL AND {RetryDue(cutoff)}
        AND NOT EXISTS (SELECT 1 FROM sys_detail_fault f WHERE {Current}
            AND (f.next_attempt_at IS NULL OR f.next_attempt_at>{cutoff}))
        """;

    internal const string Current = "f.source_id=s.id AND s.exec_status<>'success' AND f.input_hash=" + Hash;
}
