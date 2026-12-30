using System.Net.Http.Headers;
using KSpider.Crawler.Channel;

namespace KSpider.Crawler.Kernel;

/// <summary>轮次请求依赖的共享许可和归属检查。归还不跟随请求取消，补记策略由仓储负责。</summary>
internal interface IHostPermits
{
    /// <summary>仅在共享主机可用且成功占用时返回本次令牌。</summary>
    Task<Guid> AcquireHostAsync(string host, CancellationToken ct);

    /// <summary>等待结束后复核任务仍属于当前节点和派发代次。</summary>
    Task CheckOwnerAsync(Dispatch task, CancellationToken ct);

    /// <summary>按原令牌归还，并在同一次写入中公布失败原因与来源等待要求。</summary>
    Task ReleaseHostAsync(string host, Guid token, string? error, TimeSpan? delay, DateTimeOffset? date);
}

/// <summary>每个主机独立排队。取得本机互斥后才可占用共享许可，退出按相反顺序交还。</summary>
internal sealed class HostGate(string host, TimeProvider clock) : IDisposable
{
    private readonly string _host = host;
    private readonly SemaphoreSlim _mutex = new(1, 1);
    private DateTimeOffset _next;
    private DateTimeOffset _cooldown;
    private string? _lastFailure;

    /// <summary>只给其他轮次短暂的交接窗口。共享抢占失败时尚无可归还的令牌，只释放本机互斥。</summary>
    internal async Task<Permit> EnterAsync(IHostPermits? store, CancellationToken ct)
    {
        if (!await _mutex.WaitAsync(TimeSpan.FromMilliseconds(750), ct))
        {
            throw SourceFailure.Defer("主机正在执行其他请求，暂缓本轮访问");
        }
        try
        {
            var remaining = _cooldown - clock.GetUtcNow();
            if (remaining > TimeSpan.Zero)
            {
                throw SourceFailure.Defer($"来源冷却中，剩余约 {Math.Ceiling(remaining.TotalSeconds)} 秒。上次失败原因：{_lastFailure}");
            }
            _lastFailure = null;
            var wait = _next - clock.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, clock, ct);
            }
            ct.ThrowIfCancellationRequested();
            var token = store is null ? Guid.Empty : await store.AcquireHostAsync(_host, ct);
            return new Permit(this, store, token);
        }
        catch
        {
            _mutex.Release();
            throw;
        }
    }

    /// <summary>本机间隔从实际发送时计算，等待或失去派发权不会消耗下一次请求的间隔。</summary>
    internal void StartRequest(int intervalMs) => _next = clock.GetUtcNow().AddMilliseconds(intervalMs);

    private void CoolDown(string reason, RetryConditionHeaderValue? retry)
    {
        _lastFailure = reason;
        var now = clock.GetUtcNow();
        var until = retry?.Date ?? now.Add(retry?.Delta ?? TimeSpan.Zero);
        _cooldown = until > now.AddMinutes(1) ? until : now.AddMinutes(1);
    }

    /// <summary>仅在本次占用期间保存响应头，正常响应的等待要求不能传递给下一次请求。</summary>
    internal sealed class Permit(HostGate gate, IHostPermits? store, Guid token) : IAsyncDisposable
    {
        internal RetryConditionHeaderValue? RetryAfter { get; set; }

        /// <summary>来源故障沿用响应头，超时的本机等待固定一分钟。二者都要向其他节点发布已收到的等待要求。</summary>
        internal void Fail(string reason, bool timedOut = false) => gate.CoolDown(reason, timedOut ? null : RetryAfter);

        /// <summary>共享发布确认后才清除本机冷却。补记耗尽时保留本机保护，仍须释放信号量。</summary>
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (store is not null)
                {
                    await store.ReleaseHostAsync(gate._host, token, gate._lastFailure, RetryAfter?.Delta, RetryAfter?.Date);
                    gate._cooldown = default;
                }
            }
            finally
            {
                gate._mutex.Release();
            }
        }
    }

    /// <summary>网关停止后释放本机排队资源。</summary>
    public void Dispose() => _mutex.Dispose();
}
