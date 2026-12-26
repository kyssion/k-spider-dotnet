using System.Diagnostics;

namespace KSpider.Crawler.Tests;

/// <summary>只在演练客户端限制同时发送的请求。每个请求从计划到达时开始消耗同一份期限。</summary>
internal static class SearchAdmission
{
    internal enum Outcome { Success, BeforeSend, CanceledInFlight, LateResponse }
    internal readonly record struct Observation(Outcome Result, long WaitMs, long TotalMs);

    /// <summary>名额包含读取和校验响应。排队超期绝不补发，外部取消、内容错误和服务异常均向调用方传播。</summary>
    internal static async Task<Observation> ReadAsync(SemaphoreSlim slots, Stopwatch clock, TimeSpan arrival,
        TimeSpan budget, Func<CancellationToken, Task> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var deadline = arrival + budget;
        var limit = (long)budget.TotalMilliseconds;
        var remaining = deadline - clock.Elapsed;
        // 若等待因调度延迟而晚于计划开始，不能在取得名额时重新计时。
        if (remaining <= TimeSpan.Zero || !await slots.WaitAsync(remaining, ct))
        {
            return new(Outcome.BeforeSend, limit, limit);
        }
        try
        {
            var start = clock.Elapsed;
            if (start >= deadline)
            {
                return new(Outcome.BeforeSend, limit, limit);
            }
            var wait = (long)(start - arrival).TotalMilliseconds;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(deadline - start);
            try
            {
                await read(stop.Token);
            }
            catch (OperationCanceledException ex) when (!ct.IsCancellationRequested &&
                (stop.IsCancellationRequested || ex.InnerException is TimeoutException))
            {
                return new(Outcome.CanceledInFlight, wait, limit);
            }
            ct.ThrowIfCancellationRequested();
            var end = clock.Elapsed;
            // 取消信号可能晚于读完响应。即使结果本身正确，也不能把迟到的响应记作按期成功。
            return new(end < deadline ? Outcome.Success : Outcome.LateResponse, wait, (long)(end - arrival).TotalMilliseconds);
        }
        finally
        {
            slots.Release();
        }
    }
}
