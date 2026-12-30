using System.Runtime.ExceptionServices;

namespace KSpider.Crawler.Engine;

/// <summary>健康资源已继续提交，批末回报仍有单条写入受阻。</summary>
internal sealed class DetailWriteException : Exception;

/// <summary>归还待办不占详情名额。其余结果均已尝试，写入隔离与内容计罚互斥。</summary>
internal enum DetailDisposition { Deferred, Saved, Isolated, Failed }

/// <summary>主机故障独立于资源状态。未发送和已发送都可能需要报告主机异常。</summary>
internal readonly record struct DetailOutcome(DetailDisposition Disposition, HttpRequestException? HostFailure = null);

/// <summary>只累计本次派发的已处理结果。保留列表或首个主机故障，不能被后续健康资源覆盖。</summary>
internal sealed class BackfillProgress(int limit, Exception? listFailure)
{
    // 额外限制推迟次数，避免节点能力不足时扫完整个历史队列。
    private const int MaxDeferred = 32;
    private int _attempted;
    private int _deferred;
    private bool _isolated;
    private bool _incomplete;
    private Exception? _firstFailure = listFailure;

    /// <summary>任一预算耗尽都不能再领取，避免额外留下 running 行。</summary>
    internal bool CanTake => _attempted < limit && _deferred < MaxDeferred;

    /// <summary>一次领取只消耗一类预算，累计时保留所有已发生的失败类别。</summary>
    internal void Record(DetailOutcome outcome)
    {
        _firstFailure ??= outcome.HostFailure;
        if (outcome.Disposition == DetailDisposition.Deferred)
        {
            _deferred++;
            return;
        }
        _attempted++;
        _isolated |= outcome.Disposition == DetailDisposition.Isolated;
        _incomplete |= outcome.Disposition == DetailDisposition.Failed;
    }

    /// <summary>列表及主机异常沿用原始堆栈。无请求故障时，写入隔离优先于内容失败。</summary>
    internal void ThrowIfFailed()
    {
        if (_firstFailure is not null)
        {
            ExceptionDispatchInfo.Throw(_firstFailure);
        }
        if (_isolated)
        {
            throw new DetailWriteException();
        }
        if (_incomplete)
        {
            throw new InvalidDataException("本轮存在未完成的详情");
        }
    }
}
