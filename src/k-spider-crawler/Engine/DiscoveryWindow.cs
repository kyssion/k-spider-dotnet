using KSpider.Crawler.Channel;
using KSpider.Crawler.Parser;
using KSpider.Grpc.Execution;

namespace KSpider.Crawler.Engine;

/// <summary>一次派发内的普通列表缓冲。每轮独立创建，避免并发任务共享游标、去重键或计数。</summary>
/// <param name="parser">由列表适配器选择的解析器，必须在主机许可内完成枚举。</param>
/// <param name="rule">本轮任务快照中的采集规则。</param>
/// <param name="batchLimit">覆盖和追加的整批上限。追新传空，逐页交给仓储排除存量后再截取。</param>
internal sealed class DiscoveryWindow(RuleParser parser, CrawlRule rule, int? batchLimit)
{
    // 嵌套 HTML 可能使条目总和大于响应本身，两项预算分别跨页累计。
    private const int MaxBytes = 32 * 1024 * 1024;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly List<Listing> _rows = [];
    private int _responseBytes;
    private int _retainedBytes;

    /// <summary>当前待提交的去重条目。调用方必须等待提交完成才能读取下一页。</summary>
    internal IReadOnlyList<Listing> Rows => _rows;

    /// <summary>与待提交条目对应的去重前数量，包含本轮已见过的链接。</summary>
    internal int Discovered { get; private set; }

    /// <summary>触及扫描硬上限时，剩余链接数未知，须与保存名额用尽区分。</summary>
    internal bool Capped => _seen.Count == ChannelRound.ScanLimit;

    /// <summary>列表内容或整批上限要求停止，最大页数由调用方控制。</summary>
    internal bool ShouldStop { get; private set; }

    /// <summary>追新只复用上页缓冲空间，保留跨页去重和字节预算。重复页仍可能有后续新稿。</summary>
    internal void ReadPage(byte[] raw, Uri page, CancellationToken ct)
    {
        if (batchLimit is null)
        {
            _rows.Clear();
            Discovered = 0;
        }
        _responseBytes += raw.Length;
        if (_responseBytes > MaxBytes)
        {
            throw new InvalidDataException("列表响应累计超限");
        }

        var before = Discovered;
        foreach (var row in parser.Read(raw, rule, page))
        {
            ct.ThrowIfCancellationRequested();
            Discovered++;
            if (!_seen.Add(row.Address.AbsoluteUri))
            {
                continue;
            }
            _retainedBytes += row.Raw.Length;
            if (_retainedBytes > MaxBytes)
            {
                throw new InvalidDataException("列表条目累计超限");
            }
            _rows.Add(row);
            if (Capped || _rows.Count == batchLimit)
            {
                ShouldStop = true;
                return;
            }
        }
        if (_seen.Count == 0)
        {
            throw new InvalidDataException("列表未发现允许的资源");
        }
        ShouldStop = Discovered == before;
    }
}
