using KSpider.Admin.Repository.Models;

namespace KSpider.Admin.Repository.Postgres;

/// <summary>同页同条件一次只扫描一份正文。查询开始后到达的读者等待下一次扫描，保证能看到请求开始前的提交。</summary>
internal sealed class ArticleSearchQueue
{
    internal readonly record struct Key(int Page, int Size, long? Channel, string? Status, string Text,
        DateTimeOffset? PublishedFrom = null, DateTimeOffset? PublishedTo = null);

    private sealed class Group(Func<CancellationToken, Task<PageResult<ArticleView>>> read) : IDisposable
    {
        internal readonly Func<CancellationToken, Task<PageResult<ArticleView>>> Read = read;
        internal readonly TaskCompletionSource<PageResult<ArticleView>> Completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly CancellationTokenSource Stop = new();
        internal int Readers;
        internal Task Stopping = Task.CompletedTask;

        /// <summary>只在等候组被撤销或驱动已完成查询及取消回调后释放。</summary>
        public void Dispose() => Stop.Dispose();
    }

    // 无键表示空闲，空值表示只有正在执行的查询。字典只保留下一组，绝不返回上一组的结果。
    private readonly Dictionary<Key, Group?> _next = [];
    private readonly Lock _gate = new();

    /// <summary>不同页和筛选条件相互独立。等候者不占连接，取消只影响当前读者。</summary>
    internal async Task<PageResult<ArticleView>> ReadAsync(Key key,
        Func<CancellationToken, Task<PageResult<ArticleView>>> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Group group;
        bool first;
        lock (_gate)
        {
            first = !_next.TryGetValue(key, out var pending);
            group = pending ?? new Group(read);
            group.Readers++;
            _next[key] = first ? null : group;
        }
        if (first)
        {
            _ = RunAsync(key, group);
        }
        try
        {
            return await group.Completion.Task.WaitAsync(ct);
        }
        finally
        {
            lock (_gate)
            {
                // 仅最后一名读者放弃时撤销整组。取消回调不可同步阻塞其他条件的查询。
                if (--group.Readers == 0 && group.Completion.TrySetCanceled(ct))
                {
                    if (_next[key] == group)
                    {
                        _next[key] = null;
                        group.Dispose();
                    }
                    else
                    {
                        group.Stopping = group.Stop.CancelAsync();
                    }
                }
            }
        }
    }

    // 每次推进都先封闭本组，再取新快照。即使上次数据库操作失败，也要为后来者重新执行。
    private async Task RunAsync(Key key, Group current)
    {
        while (true)
        {
            try
            {
                current.Completion.TrySetResult(await current.Read(current.Stop.Token));
            }
            catch (OperationCanceledException ex)
            {
                current.Completion.TrySetCanceled(ex.CancellationToken);
            }
            catch (Exception ex)
            {
                current.Completion.TrySetException(ex);
            }

            Group? next;
            lock (_gate)
            {
                _next.Remove(key, out next);
                if (next is not null)
                {
                    _next.Add(key, null);
                }
            }
            // 读者已全部取消，释放前等驱动回调结束。取消回调异常不能截断后续组的推进。
            await current.Stopping.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            current.Dispose();
            if (next is null)
            {
                return;
            }
            current = next;
        }
    }
}
