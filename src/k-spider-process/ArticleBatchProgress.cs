using Npgsql;

namespace KSpider.Process;

/// <summary>一次扫描只能归入一种结果。拒写优先于解析结果，未匹配解析器的行仍占扫描名额。</summary>
internal enum ArticleRowStatus { Succeeded, Failed, Skipped, Isolated }

/// <summary>隔离行携带原始拒写异常，批次只保留其中第一项。</summary>
internal readonly record struct ArticleRowResult(ArticleRowStatus Status, PostgresException? Rejection = null);

/// <summary>仅累计本事务内已完成的行，不持有原文。提交前的统计不得作为已落库结果对外报告。</summary>
internal sealed class ArticleBatchProgress
{
    private PostgresException? _firstRejection;
    private int _isolated;

    internal int Succeeded { get; private set; }
    internal int Failed { get; private set; }
    internal int Skipped { get; private set; }
    internal int Scanned => Succeeded + Failed + Skipped + _isolated;
    internal long LastId { get; private set; }

    /// <summary>按实际领取顺序推进。轮转队列不保证编号递增，不能取最大编号代替最后一条。</summary>
    internal void Record(long id, ArticleRowResult result)
    {
        switch (result.Status)
        {
            case ArticleRowStatus.Succeeded:
                Succeeded++;
                break;
            case ArticleRowStatus.Failed:
                Failed++;
                break;
            case ArticleRowStatus.Skipped:
                Skipped++;
                break;
            case ArticleRowStatus.Isolated when result.Rejection is { } error:
                _firstRejection ??= error;
                _isolated++;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(result));
        }
        LastId = id;
    }

    /// <summary>增量整批提交成功后才允许把隔离数与首个拒写交给调用方。</summary>
    internal KDbException? CommittedFailure() => _firstRejection is null ? null : new KDbException(_firstRejection, _isolated);
}
