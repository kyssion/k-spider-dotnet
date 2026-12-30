using KSpider.Admin.Repository.Exceptions;
using LinqToDB.Data;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>任务派发沿用调用方的事务与连接。先锁渠道，再锁目标节点，提交或回滚时一起释放。</summary>
internal sealed class TaskAssignmentLocks(int capacity)
{
    /// <summary>建单应答丢失时的复核与重派、放弃都要等在途建单提交，后续语句才能看到最新状态。</summary>
    internal static async Task LockChannelAsync(DataConnection db, long channelId, CancellationToken ct)
    {
        await db.ExecuteAsync("SET LOCAL lock_timeout='2s'", ct);
        await db.ExecuteAsync("SELECT id FROM channel WHERE id=@channel FOR UPDATE", ct,
            new DataParameter("channel", channelId));
    }

    /// <summary>节点锁与计数必须分两条语句，避免沿用锁等待前的快照。同节点换代时排除正在替换的任务。</summary>
    internal async Task LockNodeAndRequireCapacityAsync(DataConnection db, Guid target, long? replacing, CancellationToken ct)
    {
        await db.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@target::text,3737))", ct,
            new DataParameter("target", target));
        var available = await db.ExecuteAsync<bool>("""
            SELECT count(*) < @capacity FROM sys_task
            WHERE node_id=@target AND status IN ('pushing','pushed','running')
              AND (@replacing::bigint IS NULL OR id<>@replacing)
            """, ct, new DataParameter("target", target), new DataParameter("capacity", capacity),
            new DataParameter("replacing", replacing));
        // 两个入口都要先回滚再报告满载，避免持锁尝试其他节点。
        if (!available)
        {
            throw new NodeFullException();
        }
    }
}
