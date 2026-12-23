using System.Collections.Concurrent;

namespace KSpider.Admin.Scheduler;

/// <summary>
///     进程内最近运行时间缓存；启动时从调度进度及历史恢复，建任务后立即更新。
/// </summary>
/// <remarks>
///     缓存不是事实源：admin 重启后会取进度和现存任务建单时间中的较新值；它只避免每个 tick
///     对每个渠道重复查询 JSONB。数据库时间按 UTC 处理。
/// </remarks>
public sealed class ChannelRuntimeCache
{
    private readonly ConcurrentDictionary<long, DateTimeOffset> _lastRuns = new();

    /// <summary>
    ///     用启动时读取的最近运行时间重置缓存。
    /// </summary>
    /// <param name="lastRuns">channel_id → 最近任务创建时间。</param>
    public void Reset(IReadOnlyDictionary<long, DateTime> lastRuns)
    {
        _lastRuns.Clear();
        foreach (var (channelId, lastRun) in lastRuns)
        {
            _lastRuns[channelId] = ToOffset(lastRun);
        }
    }

    /// <summary>
    ///     读取渠道最近运行时间。
    /// </summary>
    /// <param name="channelId">渠道主键。</param>
    /// <returns>最近运行时间；没有历史时为 null。</returns>
    public DateTimeOffset? GetLastRun(long channelId)
    {
        return _lastRuns.TryGetValue(channelId, out var lastRun) ? lastRun : null;
    }

    /// <summary>
    ///     记录一轮已启动。
    /// </summary>
    /// <param name="channelId">渠道主键。</param>
    /// <param name="now">启动时间。</param>
    public void MarkStarted(long channelId, DateTimeOffset now)
    {
        // 数据库时钟回拨时与持久化更新的 greatest 保持一致。
        _lastRuns.AddOrUpdate(channelId, now, (_, previous) => previous > now ? previous : now);
    }

    private static DateTimeOffset ToOffset(DateTime value)
    {
        return value.Kind == DateTimeKind.Utc
            ? new DateTimeOffset(value)
            : new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }
}
