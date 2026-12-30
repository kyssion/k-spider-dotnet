using KSpider.Admin.Repository.Postgres;
using KSpider.Admin.Scheduler;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KSpider.Admin.Tests;

[TestClass]
public sealed class ChannelScheduleEvaluatorTests
{
    private readonly ChannelScheduleEvaluator _evaluator = new();
    private const string RepeatedHour = """{"enabled":true,"cron":"30 1 * * *","timezone":"America/New_York"}""";

    /// <summary>巡检在宽限期截止时核对同一计划。纽约回拨时，第二个 01:30 不能再触发一次。</summary>
    [TestMethod]
    [DataRow("""{"enabled":true,"interval_seconds":60}""", 0, 59, false)]
    [DataRow("""{"enabled":true,"interval_seconds":60}""", 0, 60, true)]
    [DataRow("""{"enabled":false,"interval_seconds":60}""", 0, 61, false)]
    [DataRow(RepeatedHour, 0, 59, false)]
    [DataRow(RepeatedHour, 0, 60, true)]
    [DataRow(RepeatedHour, 60, 3600, false)]
    public void MonitorAndSchedulerAgreeAtGraceCutoff(string json, int offset, int elapsed, bool expected)
    {
        var baseline = new DateTimeOffset(2026, 11, 1, 5, 29, 0, TimeSpan.Zero).AddSeconds(offset);
        var cutoff = baseline.AddSeconds(elapsed);
        var schedule = ChannelSchedule.Parse(json);
        Assert.AreEqual(expected, _evaluator.IsDue(schedule, cutoff, baseline));
        Assert.AreEqual(expected, PostgresOperationsRepository.IsStale(json, cutoff.AddHours(3).UtcDateTime,
            baseline.UtcDateTime, 3));
    }

    /// <summary>日历变更阻止调度追溯旧分钟，巡检的宽限起点仍取采集时间。坏计划只在巡检降级。</summary>
    [TestMethod]
    public void MonitorRetainsWriteBaselineAndToleratesBrokenSchedule()
    {
        const string json = """{"enabled":true,"cron":"0 9 * * *","timezone":"UTC"}""";
        var last = new DateTimeOffset(2026, 1, 10, 8, 0, 0, TimeSpan.Zero);
        var cutoff = last.AddHours(2);
        Assert.IsFalse(_evaluator.IsDue(ChannelSchedule.Parse(json), cutoff, last, cutoff.AddMinutes(-1)));
        Assert.IsTrue(PostgresOperationsRepository.IsStale(json, cutoff.AddHours(1).UtcDateTime, last.UtcDateTime, 1));
        Assert.IsFalse(PostgresOperationsRepository.IsStale(null, cutoff.UtcDateTime, last.UtcDateTime, 1));
        Assert.ThrowsExactly<FormatException>(() => ChannelSchedule.Parse("bad"));
        Assert.IsFalse(PostgresOperationsRepository.IsStale("bad", cutoff.UtcDateTime, last.UtcDateTime, 2));
        Assert.IsTrue(PostgresOperationsRepository.IsStale("bad", cutoff.UtcDateTime, last.UtcDateTime, 1));
    }

    [TestMethod]
    public void DisabledScheduleIsNeverDue()
    {
        Assert.IsFalse(_evaluator.IsDue(
            new ChannelSchedule(false, 60),
            DateTimeOffset.UtcNow,
            null));
    }

    [TestMethod]
    public void FirstRunIsDueImmediately()
    {
        Assert.IsTrue(_evaluator.IsDue(
            new ChannelSchedule(true, 60),
            DateTimeOffset.UtcNow,
            null));
    }

    [TestMethod]
    public void WaitsForInterval()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.IsFalse(_evaluator.IsDue(
            new ChannelSchedule(true, 60),
            now,
            now.AddSeconds(-59)));
    }

    [TestMethod]
    public void DueAfterInterval()
    {
        var now = DateTimeOffset.UtcNow;
        Assert.IsTrue(_evaluator.IsDue(
            new ChannelSchedule(true, 60),
            now,
            now.AddSeconds(-60)));
    }
}
