using System.Text.Json;
using KSpider.Admin.Common.Json;
using KSpider.Admin.Repository.Abstractions;
using KSpider.Admin.Repository.Models;
using KSpider.Admin.Tasks;

namespace KSpider.Admin.Tests.TestSupport;

internal sealed class FakeTaskRepository : ITaskRepository
{
    // 状态集合从 AdminTaskStatus 枚举派生，与生产 SQL、状态机共用同一事实源。
    // 条件更新语义必须忠实镜像真实仓储，否则单元测试会掩盖 SQL 漂移（issue-tracker S 的教训）。
    private static readonly IReadOnlySet<string> NonTerminalStatuses =
        Enum.GetValues<AdminTaskStatus>()
            .Where(status => !status.IsTerminal())
            .Select(status => status.ToDbValue())
            .ToHashSet();

    private readonly Dictionary<long, SysTaskRecord> _tasks = new();
    // 模拟独立于 sys_task 的进度，清理终态行时仍保留调度基准。
    private readonly Dictionary<long, DateTime> _progress = new();
    private long _nextId = 1;

    public IReadOnlyCollection<SysTaskRecord> Tasks => _tasks.Values;

    /// <summary>允许测试单独推进数据库时间，模拟开发虚拟机挂起后与宿主机的偏差。</summary>
    public DateTime? DatabaseUtcNow { get; set; }

    public Task<DateTime> GetDatabaseUtcNowAsync(CancellationToken cancellationToken) =>
        Task.FromResult(DatabaseUtcNow ?? DateTime.UtcNow);

    public void Seed(SysTaskRecord task)
    {
        _tasks[task.Id] = task;
        if (TaskDetail.ReadForDispatch(task.TaskDetailJson) is { } detail &&
            task.CreateTime > _progress.GetValueOrDefault(detail.ChannelId))
        {
            _progress[detail.ChannelId] = task.CreateTime;
        }
        _nextId = Math.Max(_nextId, task.Id + 1);
    }

    /// <summary>在持久化前后分别注入拒写和响应丢失，验证不确定提交的复核。</summary>
    internal Action<long?, bool>? OnInsert { get; set; }

    public Task<SysTaskRecord> InsertAsync(SysTaskInsert insert, CancellationToken cancellationToken)
    {
        OnInsert?.Invoke(insert.RequiredChannelId, false);
        var now = DatabaseUtcNow ?? DateTime.UtcNow;
        var task = new SysTaskRecord(
            _nextId++,
            insert.NodeId,
            insert.TaskType,
            insert.TaskDetailJson,
            insert.Status,
            insert.ExtraJson,
            now,
            now);
        Seed(task);
        OnInsert?.Invoke(insert.RequiredChannelId, true);
        return Task.FromResult(task);
    }

    /// <summary>在指定状态的读取前注入故障，区分取消预检和已提交后的通知。</summary>
    internal Action<SysTaskRecord?, CancellationToken>? OnRead { get; set; }

    public Task<SysTaskRecord?> GetAsync(long id, CancellationToken cancellationToken)
    {
        var row = _tasks.GetValueOrDefault(id);
        OnRead?.Invoke(row, cancellationToken);
        return Task.FromResult(row);
    }

    public Task<(DateTime? LastRunAt, long? ActiveId)> RecoverRoundAsync(long channelId, CancellationToken ct)
    {
        var active = _tasks.Values.FirstOrDefault(t => !IsTerminal(t.Status)
            && TaskDetail.ReadForDispatch(t.TaskDetailJson)?.ChannelId == channelId);
        return Task.FromResult((_progress.TryGetValue(channelId, out var last) ? last : (DateTime?)null, active?.Id));
    }

    public Task<IReadOnlyList<SysTaskRecord>> FindNonTerminalAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<SysTaskRecord>>(
            _tasks.Values.Where(task => !IsTerminal(task.Status)).ToList());
    }

    public Task<IReadOnlyList<SysTaskRecord>> FindNonTerminalByNodeAsync(
        Guid nodeId,
        CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<SysTaskRecord>>(
            _tasks.Values
                .Where(task => !IsTerminal(task.Status) && task.NodeId == nodeId)
                .ToList());
    }

    public Task<IReadOnlyList<SysTaskRecord>> FindStaleAsync(
        DateTime beforeUtc,
        int limit,
        CancellationToken cancellationToken,
        (DateTime UpdatedAt, long Id)? after = null, DateTime? observedAt = null)
    {
        return Task.FromResult<IReadOnlyList<SysTaskRecord>>(
            _tasks.Values
                .Where(task => !IsTerminal(task.Status) && (task.UpdateTime < beforeUtc ||
                    observedAt >= task.CreateTime.AddSeconds(TaskDetail.ReadForDispatch(task.TaskDetailJson)?.MaxRuntimeSeconds ?? 86400)))
                .Where(task => after is null || (task.UpdateTime, task.Id).CompareTo(after.Value) > 0)
                .OrderBy(task => task.UpdateTime)
                .ThenBy(task => task.Id)
                .Take(limit)
                .ToList());
    }

    public Task<IReadOnlyDictionary<long, DateTime>> GetLastRunTimesAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyDictionary<long, DateTime>>(new Dictionary<long, DateTime>(_progress));
    }

    public Task<bool> TryMarkPushedAsync(long id, string token, CancellationToken cancellationToken)
    {
        return Task.FromResult(UpdateIf(id, "pushing", token, task => task with
        {
            Status = "pushed",
            UpdateTime = DateTime.UtcNow,
        }));
    }

    public Task<bool> TryMarkPushFailedAsync(
        long id,
        string token,
        string failure,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(UpdateIf(id, "pushing", token, task =>
        {
            var extra = AdminJson.Deserialize<Dictionary<string, JsonElement>>(task.ExtraJson) ?? new();
            extra["last_error"] = JsonSerializer.SerializeToElement(failure);
            return task with { Status = "push_failed", ExtraJson = AdminJson.Serialize(extra), UpdateTime = DateTime.UtcNow };
        }));
    }

    public Task<bool> TryCancelAsync(long id, string reason, CancellationToken cancellationToken)
    {
        return Task.FromResult(UpdateIf(id, null, null, task => task with
        {
            Status = "cancelled",
            UpdateTime = DateTime.UtcNow,
        }, NonTerminalStatuses));
    }

    public Task<bool> TryRedispatchAsync(
        SysTaskRecord expected,
        Guid nodeId,
        string token,
        CancellationToken cancellationToken,
        bool manual = false)
    {
        if (!_tasks.TryGetValue(expected.Id, out var existing) || existing != expected)
        {
            return Task.FromResult(false);
        }
        if (manual)
        {
            var detail = AdminJson.Deserialize<TaskDetail>(expected.TaskDetailJson);
            if (expected.Status is not ("push_failed" or "run_failed") || expected.TaskType != TaskTypes.ChannelRound ||
                detail?.RoundType != RoundTypes.List || _tasks.Values.Any(other => other.Id != expected.Id &&
                    !IsTerminal(other.Status) && AdminJson.Deserialize<TaskDetail>(other.TaskDetailJson)?.ChannelId == detail.ChannelId))
            {
                return Task.FromResult(false);
            }
        }
        return Task.FromResult(UpdateIf(expected.Id, expected.Status, null, task =>
        {
            // 与 SQL 一样只改派发字段，手动重试不消耗后台重试次数。
            var extra = AdminJson.Deserialize<Dictionary<string, JsonElement>>(task.ExtraJson) ?? new();
            extra.Remove("last_error");
            extra["dispatch_token"] = JsonSerializer.SerializeToElement(token);
            if (!manual)
            {
                var failCount = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson)?.FailCount ?? 0;
                extra["fail_count"] = JsonSerializer.SerializeToElement(failCount + 1);
            }
            extra["redispatched_at"] = JsonSerializer.SerializeToElement(DateTime.UtcNow);
            return task with
            {
                NodeId = nodeId,
                Status = "pushing",
                ExtraJson = AdminJson.Serialize(extra),
                UpdateTime = DateTime.UtcNow,
            };
        }, NonTerminalStatuses));
    }

    public Task<bool> TryAbandonAsync(SysTaskRecord expected, string reason, CancellationToken cancellationToken)
    {
        return Task.FromResult(_tasks.GetValueOrDefault(expected.Id) == expected &&
            UpdateIf(expected.Id, expected.Status, null, task => task with
            {
                Status = "abandoned",
                UpdateTime = DateTime.UtcNow,
            }, NonTerminalStatuses));
    }

    public Task<int> DeleteTerminalOlderThanAsync(
        DateTime cutoffUtc,
        int batchSize,
        CancellationToken cancellationToken)
    {
        var expired = _tasks.Values
            .Where(task => IsTerminal(task.Status) && task.UpdateTime < cutoffUtc)
            .OrderBy(task => task.UpdateTime)
            .Take(batchSize)
            .ToList();
        foreach (var task in expired)
        {
            _tasks.Remove(task.Id);
        }

        return Task.FromResult(expired.Count);
    }

    public Task<PageResult<SysTaskRecord>> QueryAsync(TaskQuery query, CancellationToken cancellationToken)
    {
        var filtered = _tasks.Values
            .Where(task => query.Status is null || task.Status == query.Status)
            .Where(task => query.NodeId is null || task.NodeId == query.NodeId)
            .OrderByDescending(task => task.Id)
            .ToList();
        return Task.FromResult(FakePagination.Slice(filtered, query.Page, query.PageSize));
    }

    private bool UpdateIf(
        long id,
        string? expectedStatus,
        string? expectedToken,
        Func<SysTaskRecord, SysTaskRecord> update,
        IReadOnlySet<string>? allowedStatuses = null)
    {
        if (!_tasks.TryGetValue(id, out var task))
        {
            return false;
        }

        if (expectedStatus is not null && task.Status != expectedStatus)
        {
            return false;
        }

        if (allowedStatuses is not null && !allowedStatuses.Contains(task.Status))
        {
            return false;
        }

        if (expectedToken is not null)
        {
            var extra = AdminJson.Deserialize<TaskExtraView>(task.ExtraJson);
            if (extra?.DispatchToken != expectedToken)
            {
                return false;
            }
        }

        _tasks[id] = update(task);
        return true;
    }

    private static bool IsTerminal(string status)
    {
        return status is "success" or "abandoned" or "cancelled";
    }
}
