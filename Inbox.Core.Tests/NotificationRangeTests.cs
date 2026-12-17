using Inbox.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Inbox.Core.Tests;

[TestClass]
public sealed class NotificationRangeTests
{
    private sealed class LocalClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => zone;
        public override DateTimeOffset GetUtcNow() => now;
    }

    [TestMethod]
    public void LastMonthMeansThirtyLocalCalendarDaysIncludingToday()
    {
        var today = new DateOnly(2026, 1, 10);
        Assert.AreEqual((new DateOnly(2025, 12, 12), today), new NotificationRange().Dates(today));
        Assert.AreEqual((today, today), new NotificationRange(Period.Today).Dates(today));
        Assert.AreEqual((today.AddDays(-1), today.AddDays(-1)), new NotificationRange(Period.Yesterday).Dates(today));
        Assert.AreEqual((today.AddDays(-6), today), new NotificationRange(Period.Last7Days).Dates(today));
        Assert.AreEqual((today.AddDays(-89), today), new NotificationRange(Period.Last90Days).Dates(today));
    }

    [TestMethod]
    [DataRow(3, 8, 23)]
    [DataRow(11, 1, 25)]
    public void LocalDaysRespectDaylightSavingAndMidnight(int month, int day, int hours)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var clock = new LocalClock(new DateTimeOffset(2026, month, day, 14, 0, 0, TimeSpan.Zero), zone);
        var period = new NotificationRange(Period.Today).Resolve(clock);
        Assert.AreEqual(TimeSpan.FromHours(hours), period.End - period.Start);
        Assert.IsTrue(period.Contains(period.Start));
        Assert.IsTrue(period.Contains(period.End.AddSeconds(-1)));
        Assert.IsFalse(period.Contains(period.End));
        Assert.IsFalse(period.Contains(period.Start.AddSeconds(-1)));
        Assert.AreEqual(period.Start, new NotificationRange(Period.Yesterday).Resolve(clock).End);
    }

    [TestMethod]
    public void CustomDatesIncludeTheEntireLastDayAndRejectInvertedRanges()
    {
        var first = new DateOnly(2026, 11, 30);
        var last = new DateOnly(2026, 12, 1);
        var range = new NotificationRange(Period.Custom, first, last);
        var clock = new LocalClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero), TimeZoneInfo.Utc);
        var bounds = range.Resolve(clock);
        Assert.AreEqual(TimeSpan.FromDays(2), bounds.End - bounds.Start);
        Assert.AreEqual(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), bounds.End);
        Assert.Throws<ArgumentException>(() => new NotificationRange(Period.Custom, last, first).Resolve(clock));
        Assert.Throws<ArgumentException>(() => new NotificationRange(Period.Custom, first, last.AddYears(1)).Resolve(clock));
    }

    [TestMethod]
    public void EachThreadAppearsOnceWithLocalWeekAndMonthBoundaries()
    {
        var today = new DateOnly(2026, 12, 18); // Friday
        var groups = ThreadGroup.ByDate([Row(18), Row(17), Row(16), Row(14), Row(13), Row(1), Row(0)],
            today, DayOfWeek.Monday, TimeZoneInfo.Utc);
        CollectionAssert.AreEqual(new[] { DateGroup.Today, DateGroup.Yesterday, DateGroup.EarlierThisWeek,
            DateGroup.EarlierThisMonth, DateGroup.Older }, groups.Select(g => g.Group).ToArray());
        CollectionAssert.AreEqual(new[] { 1, 1, 2, 2, 1 }, groups.Select(g => g.Threads.Count).ToArray());
        Assert.AreEqual(7, groups.SelectMany(g => g.Threads).DistinctBy(t => t.Id).Count());
        var sunday = ThreadGroup.ByDate([Row(13)], today, DayOfWeek.Sunday, TimeZoneInfo.Utc);
        Assert.AreEqual(DateGroup.EarlierThisWeek, sunday.Single().Group);
    }

    [TestMethod]
    public void PendingHeadersCoverOnlyPossibleCalendarGroupsBeforeAnyPageArrives()
    {
        var today = new DateOnly(2026, 12, 18);
        var pending = ThreadGroup.Pending(default, today, DayOfWeek.Monday, null);
        var empty = ThreadGroup.ByDate([], today, DayOfWeek.Monday, TimeZoneInfo.Utc, pending);
        CollectionAssert.AreEqual(new[] { DateGroup.Today, DateGroup.Yesterday, DateGroup.EarlierThisWeek,
            DateGroup.EarlierThisMonth, DateGroup.Older }, empty.Select(g => g.Group).ToArray());
        Assert.IsTrue(empty.All(group => group.IsLoading && group.Threads.Count == 0));
        var remaining = ThreadGroup.Pending(default, today, DayOfWeek.Monday, today);
        var partial = ThreadGroup.ByDate([Row(18), Row(15)], today, DayOfWeek.Monday, TimeZoneInfo.Utc, remaining);
        CollectionAssert.AreEqual(empty.Select(g => g.Group).ToArray(), partial.Select(g => g.Group).ToArray());
        Assert.IsFalse(partial[0].IsLoading);
        Assert.IsTrue(partial[2].IsLoading);
        Assert.HasCount(1, partial[2].Threads);
        Assert.AreEqual(DateGroup.None, ThreadGroup.Pending(default, today, DayOfWeek.Monday, today.AddDays(-29)));
    }

    [TestMethod]
    public void PendingHeadersHonorShortRangesLocalWeeksAndMonthCrossings()
    {
        var today = new DateOnly(2026, 12, 2);
        Assert.AreEqual(DateGroup.Today, ThreadGroup.Pending(new(Period.Today), today, DayOfWeek.Monday, null));
        Assert.AreEqual(DateGroup.Yesterday, ThreadGroup.Pending(new(Period.Yesterday), today, DayOfWeek.Monday, null));
        Assert.AreEqual(DateGroup.Today | DateGroup.Yesterday | DateGroup.EarlierThisWeek | DateGroup.Older,
            ThreadGroup.Pending(default, today, DayOfWeek.Monday, null));
        var lastMonth = new NotificationRange(Period.Custom, today.AddDays(-31), today.AddDays(-3));
        Assert.AreEqual(DateGroup.Older, ThreadGroup.Pending(lastMonth, today, DayOfWeek.Monday, null));
        Assert.AreEqual(DateGroup.EarlierThisWeek | DateGroup.Older,
            ThreadGroup.Pending(lastMonth, today, DayOfWeek.Sunday, null));
        var monday = new DateOnly(2026, 12, 14);
        Assert.AreEqual(DateGroup.EarlierThisMonth, ThreadGroup.Pending(new(Period.Last7Days), monday,
            DayOfWeek.Monday, monday.AddDays(-1)));
    }

    [TestMethod]
    public void YesterdayAndCurrentWeekTakePrecedenceAcrossMonths()
    {
        var groups = ThreadGroup.ByDate([Row(2), Row(1), Row(0), Row(-1)],
            new DateOnly(2026, 12, 2), DayOfWeek.Monday, TimeZoneInfo.Utc);
        CollectionAssert.AreEqual(new[] { DateGroup.Today, DateGroup.Yesterday, DateGroup.EarlierThisWeek,
            DateGroup.Older }, groups.Select(g => g.Group).ToArray());
        var local = ThreadGroup.ByDate([Row(2)], new DateOnly(2026, 12, 2), DayOfWeek.Monday,
            TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"));
        Assert.AreEqual(DateGroup.Yesterday, local.Single().Group);
    }

    private static NotificationThread Row(int day) => new(day.ToString(), "org/project", 42 + day, ThreadKind.Issue,
        "Item", new DateTimeOffset(2026, 12, 1, 1, 0, 0, TimeSpan.Zero).AddDays(day - 1),
        null, InboxSection.Inbox, "mention");
}
