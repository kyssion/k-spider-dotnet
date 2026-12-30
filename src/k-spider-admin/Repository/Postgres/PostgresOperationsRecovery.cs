using KSpider.Admin.Repository.Models;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>集中管理详情隔离和主机许可的核对条件，查询与人工恢复必须指向同一代输入或占用。</summary>
internal sealed class PostgresOperationsRecovery(IAdminDbConnectionFactory factory) : PostgresRepositoryBase(factory)
{
    // 查询与写入共用同一保护条件。若排队期间有迟到的补记或已经换代，UPDATE 会按最新行重新核对。
    private const string Reviewable = """
        lease_token IS NOT NULL AND lease_until<=statement_timestamp()
        AND (cooldown_until IS NULL OR cooldown_until<=statement_timestamp())
        """;

    /// <summary>在巡检已打开的连接中读取等待状态，仅对当前可恢复的占用公开核对编号。</summary>
    internal static Task<List<HostWaitView>> ReadHostWaitsAsync(DataConnection db, CancellationToken ct) =>
        db.QueryToListAsync(r => new HostWaitView(r.GetString(0),
            r.IsDBNull(1) ? null : GetDateTime(r, 1), GetNullableString(r, 2),
            r.IsDBNull(3) ? null : GetDateTime(r, 3), r.IsDBNull(4) ? null : r.GetGuid(4)), $"""
            SELECT host,cooldown_until,last_error,lease_until,CASE WHEN {Reviewable} THEN review_id END
            FROM sys_host_cooldown WHERE cooldown_until>statement_timestamp() OR lease_until<=statement_timestamp()
            ORDER BY host
            """, ct);

    /// <summary>仅解除核对过的占用。旧编号不能解除下一次请求，也不能缩短已知等待期限。</summary>
    internal Task<int> ResumeHostAsync(Guid id, CancellationToken ct) =>
        ExecuteAsync(db => db.ExecuteAsync($"""
            UPDATE sys_host_cooldown SET lease_token=NULL,lease_until=NULL,released_token=NULL,review_id=gen_random_uuid()
            WHERE review_id=@id AND {Reviewable}
            """, ct, Parameter("id", id)), ct);

    // 全局汇总、分渠道计数和人工处理列表必须采用同一输入版本判定。
    internal const string CurrentFaults = "FROM sys_detail_fault f JOIN data_source s ON " + DetailInputs.Current;

    /// <summary>按稳定的隔离编号翻页，期间恢复其他条目不会跳过后续故障。</summary>
    internal Task<List<DetailFaultView>> DetailFaultsAsync(long after, CancellationToken ct) =>
        ExecuteAsync(db => db.QueryToListAsync(r => new DetailFaultView(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2),
            r.GetInt32(3), r.GetString(4), r.IsDBNull(5) ? null : GetDateTime(r, 5), GetDateTime(r, 6)), $"""
            SELECT f.id,f.source_id,s.channel_id,f.attempts,f.last_error,f.next_attempt_at,f.update_time
            {CurrentFaults} WHERE f.id>@after ORDER BY f.id LIMIT 100
            """, ct, Parameter("after", after)), ct);

    /// <summary>同一语句锁定并核对当前版本。仅撤销暂停，不改资源原文或内容重试状态。</summary>
    internal Task<int> ResumeDetailAsync(long id, CancellationToken ct) =>
        ExecuteAsync(db => db.ExecuteAsync($"""
            DELETE FROM sys_detail_fault WHERE id IN (
                SELECT f.id {CurrentFaults} WHERE f.id=@id AND f.next_attempt_at IS NULL FOR UPDATE OF s,f)
            """, ct, Parameter("id", id)), ct);
}
