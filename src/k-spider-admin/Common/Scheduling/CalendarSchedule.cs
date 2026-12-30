using System.Globalization;

namespace KSpider.Admin.Common.Scheduling;

/// <summary>五段日历规则只判断期间是否命中过一次，漏掉的多个时刻不逐一建单。</summary>
internal sealed class CalendarSchedule
{
    private readonly TimeZoneInfo _zone;
    private readonly HashSet<int> _days;
    private readonly HashSet<int> _weekdays;
    private readonly HashSet<int> _months;
    private readonly int[] _minutes;
    private readonly int[] _hours;

    internal CalendarSchedule(string cron, string timezone)
    {
        // 先限制长度，再分配字段和查询时区，避免异常配置拖累整个调度扫描。
        if (cron.Length > 256 || timezone.Length > 255)
        {
            throw new FormatException("cron 或时区过长");
        }
        var fields = cron.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5 || !TimeZoneInfo.TryFindSystemTimeZoneById(timezone, out var zone) ||
            !(zone.HasIanaId || timezone == "UTC") || (timezone != "UTC" && !timezone.Contains('/')))
        {
            throw new FormatException("请提供五段 cron 和有效的 IANA 时区");
        }
        _zone = zone;
        _minutes = Parse(fields[0], 0, 59).OrderDescending().ToArray();
        _hours = Parse(fields[1], 0, 23).OrderDescending().ToArray();
        _days = Parse(fields[2], 1, 31);
        _months = Parse(fields[3], 1, 12);
        _weekdays = Parse(fields[4], 0, 7).Select(n => n % 7).ToHashSet();
        if (_weekdays.Count == 7 && !_months.Any(m => _days.Min() <= DateTime.DaysInMonth(2000, m)))
        {
            throw new FormatException("cron 中的日期不存在");
        }
    }

    private static HashSet<int> Parse(string field, int min, int max)
    {
        static int Number(string text, int lower, int upper) =>
            int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= lower && n <= upper
                ? n : throw new FormatException("cron 数值越界或格式无效");

        var values = new HashSet<int>();
        foreach (var item in field.Split(','))
        {
            var parts = item.Split('/');
            var range = parts[0].Split('-');
            if (parts.Length > 2 || range.Length > 2 || parts.Length > 1 && range.Length == 1 && parts[0] != "*")
            {
                throw new FormatException("cron 步长只允许用于星号或范围");
            }
            var step = parts.Length == 1 ? 1 : Number(parts[1], 1, max - min + 1);
            var start = parts[0] == "*" ? min : Number(range[0], min, max);
            var end = parts[0] == "*" ? max : range.Length == 1 ? start : Number(range[1], start, max);
            for (var n = start; n <= end; n += step)
            {
                values.Add(n);
            }
        }
        return values;
    }

    /// <summary>按当地日历枚举候选分钟，再用 UTC 比较，跳过缺失时刻，重复时刻只保留较早的一次。</summary>
    internal bool IsDue(DateTimeOffset now, DateTimeOffset? last, DateTimeOffset? changed)
    {
        var end = now.ToUnixTimeSeconds() / 60;
        var begin = (changed ?? last ?? now).ToUnixTimeSeconds() / 60;
        if (last.HasValue)
        {
            begin = Math.Max(begin, last.Value.ToUnixTimeSeconds() / 60 + 1);
        }
        if (begin > end)
        {
            return false;
        }

        var localNow = TimeZoneInfo.ConvertTime(now, _zone).DateTime;
        var today = localNow.Date;
        // 回拨后的第二个重复小时中，墙钟较晚的分钟可能已经发生过一次。
        var skipFuture = !_zone.IsAmbiguousTime(localNow);
        var first = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(begin * 60), _zone).Date;
        // 最稀疏的可用日期为闰日，世纪平年两侧最多间隔八年。
        for (var date = today; date >= first && (today - date).Days <= 8 * 366; date = date.AddDays(-1))
        {
            var day = _days.Contains(date.Day);
            var weekday = _weekdays.Contains((int)date.DayOfWeek);
            if (!_months.Contains(date.Month) ||
                !(_days.Count == 31 || _weekdays.Count == 7 ? day && weekday : day || weekday))
            {
                continue;
            }
            foreach (var hour in _hours)
            {
                if (skipFuture && date == today && hour > localNow.Hour)
                {
                    continue;
                }
                foreach (var minute in _minutes)
                {
                    var local = date.AddHours(hour).AddMinutes(minute);
                    if ((skipFuture && local > localNow) || _zone.IsInvalidTime(local))
                    {
                        continue;
                    }
                    var offset = _zone.IsAmbiguousTime(local) ? _zone.GetAmbiguousTimeOffsets(local).Max() : _zone.GetUtcOffset(local);
                    var candidate = new DateTimeOffset(local, offset).ToUnixTimeSeconds() / 60;
                    if (candidate <= end)
                    {
                        return candidate >= begin;
                    }
                }
            }
        }
        return false;
    }
}
