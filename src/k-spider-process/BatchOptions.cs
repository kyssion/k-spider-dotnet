using System.Globalization;

namespace KSpider.Process;

/// <summary>重放必须显式指定闭区间，避免输入错误意外触发全库覆盖。</summary>
internal readonly record struct BatchOptions(int Limit, long? From, long? To, int? WatchSeconds = null)
{
    internal static bool TryParse(string[] args, out BatchOptions batch)
    {
        batch = default;
        int? limit = null;
        int? watch = null;
        long? from = null;
        long? to = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--limit" when !limit.HasValue && i + 1 < args.Length &&
                    int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var size) && size is >= 1 and <= 1000:
                    limit = size;
                    break;
                case "--replay" when !from.HasValue && i + 2 < args.Length &&
                    long.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var start) &&
                    long.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var end) &&
                    start > 0 && end >= start:
                    from = start;
                    to = end;
                    break;
                case "--watch" when !watch.HasValue && i + 1 < args.Length &&
                    int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds is >= 1 and <= 86400:
                    watch = seconds;
                    break;
                default:
                    return false;
            }
        }
        if (watch.HasValue && from.HasValue)
        {
            return false;
        }
        batch = new BatchOptions(limit ?? 100, from, to, watch);
        return true;
    }
}
