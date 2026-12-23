using KSpider.Admin.Scheduler;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

/// <summary>使用固定 UTC 时刻，不依赖执行机器时区或当前时间。</summary>
[TestClass]
public sealed class CalendarScheduleTests
{
    private readonly ChannelScheduleEvaluator _evaluator = new();

    private static ChannelSchedule Parse(string cron, string timezone = "UTC") =>
        ChannelSchedule.Parse($$"""{"enabled":true,"cron":"{{cron}}","timezone":"{{timezone}}"}""");

    [TestMethod]
    public void CoalescesMissedSlotsWithoutReplayingBeforeEditOrWithinMinute()
    {
        var schedule = Parse("0,30 9-17/2 * * 1-5", "Asia/Shanghai");
        var monday = new DateTimeOffset(2026, 3, 9, 1, 0, 0, TimeSpan.Zero);
        Assert.IsTrue(_evaluator.IsDue(schedule, monday, null));
        Assert.IsFalse(_evaluator.IsDue(schedule, monday.AddSeconds(59), monday));
        var later = monday.AddHours(5);
        Assert.IsTrue(_evaluator.IsDue(schedule, later, monday));
        Assert.IsFalse(_evaluator.IsDue(schedule, later, monday, later.AddMinutes(-1)));
        Assert.IsFalse(_evaluator.IsDue(schedule, later.AddMinutes(1), later));
        Assert.IsFalse(_evaluator.IsDue(schedule, monday.AddDays(-1), null));
        Assert.IsTrue(_evaluator.IsDue(Parse("0 1 15 * 1"), monday, null));
        Assert.IsTrue(_evaluator.IsDue(Parse("0 1 * * 7"), monday.AddDays(-1), null));
    }

    [TestMethod]
    public void SkipsSpringGapAndFiresOnlyFirstAutumnOccurrence()
    {
        var gap = new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero);
        Assert.IsFalse(_evaluator.IsDue(Parse("30 2 * * *", "America/New_York"), gap, gap.AddHours(-2)));
        var repeated = Parse("30 1 * * *", "America/New_York");
        var first = new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero);
        Assert.IsTrue(_evaluator.IsDue(repeated, first, null));
        Assert.IsTrue(_evaluator.IsDue(repeated, first.AddMinutes(35), first.AddMinutes(-1)));
        Assert.IsFalse(_evaluator.IsDue(repeated, first.AddHours(1), first));
    }

    [TestMethod]
    [DataRow("*/0 * * * *")]
    [DataRow("60 * * * *")]
    [DataRow("0 0 31 2 *")]
    [DataRow("0 * * * 7-3")]
    [DataRow("* * * * * *")]
    [DataRow("1/2 * * * *")]
    public void RejectsMalformedCalendar(string cron) =>
        Assert.ThrowsExactly<FormatException>(() => Parse(cron));

    [TestMethod]
    public void RejectsAmbiguousOrUnknownConfiguration()
    {
        Assert.ThrowsExactly<FormatException>(() => Parse("* * * * *", "Mars/Olympus"));
        Assert.ThrowsExactly<FormatException>(() => Parse("* * * * *", "Eastern Standard Time"));
        Assert.ThrowsExactly<FormatException>(() => ChannelSchedule.Parse("""{"cron":"* * * * *","timezone":"UTC","interval_seconds":5}"""));
        Assert.ThrowsExactly<FormatException>(() => ChannelSchedule.Parse("""{"timezone":"UTC"}"""));
        Assert.ThrowsExactly<FormatException>(() => ChannelSchedule.Parse("""{"enabled":true,"enabled":false}"""));
        Assert.ThrowsExactly<FormatException>(() => ChannelSchedule.Parse("""{"other":false}"""));
    }
}
