namespace KSpider.Crawler.Tests;

/// <summary>三端只改变请求归属，词、日期、到达顺序和总名额保持一致。日期档平移后仍全部落在有时间的九十天内。</summary>
internal static class SearchClientLoad
{
    internal enum Plan { Separate, Shared, ByDate }

    internal readonly record struct Query(int Client, string Word, int Hits, int Days, int Offset)
    {
        internal long Expected(int rows) => (long)rows / 600 * Days * Hits;
        internal bool Narrow => Days == 1;
    }

    // 按六篇母本匹配的篇数分层。短词走基本汉字分支，长词保留折叠规则，避免词长与日期选择率绑定。
    private static readonly (string Word, int Hits)[] Words =
        [("中国", 4), ("2026", 4), ("美光", 1), ("美光科技", 1), ("错词", 0), ("未收录长检索词", 0)];

    internal static IEnumerable<Query> Burst(bool skew)
    {
        // 每六个宽查询换一组起始日期，组内轮换首词。每四组插入一波单日查询，每端各占两条。
        int[] clients = skew ? [0, 1, 2, 0, 0, 1, 0, 0, 0, 1, 0, 0] : [0, 1, 2, 0, 1, 2, 0, 1, 2, 0, 1, 2];
        for (var i = 0; i < clients.Length; i++)
        {
            for (var j = 0; j < Words.Length; j++)
            {
                var (word, hits) = Words[(i + j) % Words.Length];
                yield return new Query(clients[i], word, hits, 75, i);
            }
            if (i % 4 == 3)
            {
                var wave = i / 4;
                for (var j = 0; j < Words.Length; j++)
                {
                    var (word, hits) = Words[j];
                    yield return new Query((wave + j) % 3, word, hits, 1, wave);
                }
            }
        }
    }

    /// <summary>名额仅在本组内有效，不给客户端的连接池或管理端添加限制。</summary>
    internal sealed class Slots(Plan plan) : IDisposable
    {
        private readonly SemaphoreSlim[] _pools = plan switch
        {
            Plan.Separate => [new(4, 4), new(4, 4), new(4, 4)],
            Plan.Shared => [new(12, 12)],
            Plan.ByDate => [new(11, 11), new(1, 1)],
            _ => throw new ArgumentOutOfRangeException(nameof(plan)),
        };

        internal SemaphoreSlim For(Query query) => plan switch
        {
            Plan.Separate => _pools[query.Client],
            Plan.ByDate when query.Narrow => _pools[1],
            _ => _pools[0],
        };

        internal int Available => _pools.Sum(p => p.CurrentCount);

        /// <summary>所有请求退出、核对名额后释放，避免下一轮继承上轮等待者。</summary>
        public void Dispose()
        {
            foreach (var pool in _pools)
            {
                pool.Dispose();
            }
        }
    }
}
