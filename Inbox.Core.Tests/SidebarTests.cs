using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Inbox.Models;
using Inbox.State;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Inbox.Core.Tests;

[TestClass]
public sealed class SidebarTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero).ToLocalTime();

    private static NotificationThread Row(int number, int day = 0) => new(number.ToString(), "org/repo",
        number, ThreadKind.Issue, "Test item", Now.AddDays(-day), null, InboxSection.Inbox, "mention");

    [TestMethod]
    public void DatePresetsReuseTheIndexAndKeepAllUpdatesFromLaterPages()
    {
        var today = DateOnly.FromDateTime(Now.LocalDateTime);
        var month = new NotificationRange(Period.Last30Days);
        var yesterday = new NotificationRange(Period.Yesterday);
        var week = new NotificationRange(Period.Last7Days);
        var quarter = new NotificationRange(Period.Last90Days);
        Assert.AreEqual(month, InboxSelectors.IndexFor(month, yesterday, today, today.AddDays(-29)));
        Assert.AreEqual(month, InboxSelectors.IndexFor(month, week, today, today.AddDays(-29)));
        Assert.AreEqual(quarter, InboxSelectors.IndexFor(month, quarter, today, today.AddDays(-29)));
        var custom = new NotificationRange(Period.Custom, today.AddDays(-29), today.AddDays(-28));
        Assert.AreEqual(month, InboxSelectors.IndexFor(month, custom, today, today.AddDays(-29)));
        Assert.AreEqual(custom, InboxSelectors.IndexFor(month, custom, today.AddDays(1), today.AddDays(-29)));
        Assert.AreEqual(month, InboxSelectors.IndexFor(custom, month, today, today.AddDays(-29)));

        Assert.AreEqual(yesterday, InboxSelectors.IndexFor(month, yesterday, today, today));
        Assert.AreEqual(week, InboxSelectors.IndexFor(month, week, today, null));
        Assert.AreEqual(month, InboxSelectors.IndexFor(month, yesterday, today, today.AddDays(-1)));

        NotificationThread[] rows = [Row(1), Row(2, 1), Row(3, 6), Row(4, 7), Row(5, 1), Row(6, 28), Row(7, 29)];
        var dayRows = InboxSelectors.WithinDates(rows, yesterday, today);
        CollectionAssert.AreEqual(new[] { 2, 5 }, dayRows.Select(t => t.Number).ToArray());
        Assert.AreSame(rows[4], dayRows[1]);
        Assert.HasCount(4, InboxSelectors.WithinDates(rows, week, today));
        Assert.HasCount(2, InboxSelectors.WithinDates(rows, custom, today));
    }

    [TestMethod]
    public void LargeListKeepsEveryMatchAndStableKeysWhenDetailsArrive()
    {
        var rows = Enumerable.Range(1, 2000).Select(n => Row(n, n / 100)).ToArray();
        var list = InboxSelectors.Group(rows, Now, DateGroup.None);
        var updated = rows.Select(t => t with { NewActivity = "Checks failed" }).ToArray();
        var refreshed = InboxSelectors.Group(updated, Now, DateGroup.None);
        Assert.AreSame(rows, list.Matches);
        Assert.HasCount(rows.Length, list.Rows.Where(r => r.Thread != null).ToArray());
        CollectionAssert.AllItemsAreUnique(list.Rows.Select(r => r.Key).ToArray());
        CollectionAssert.AreEqual(list.Rows.Select(r => r.Key).ToArray(), refreshed.Rows.Select(r => r.Key).ToArray());
    }

    [TestMethod]
    public void PagingIntoALargeGroupKeepsExistingKeysAndSelection()
    {
        var initial = Enumerable.Range(1, 50).Select(n => Row(n)).ToArray();
        var pending = DateGroup.Today | DateGroup.Yesterday;
        var list = InboxSelectors.Group(initial, Now, pending);
        var keys = new ObservableCollection<string>(list.Rows.Select(row => row.Key));
        var changes = new List<NotifyCollectionChangedAction>();
        keys.CollectionChanged += (_, change) => changes.Add(change.Action);
        var next = InboxSelectors.Group([.. initial, .. Enumerable.Range(51, 50).Select(n => Row(n))], Now, pending);
        InboxSelectors.UpdateKeys(keys, next.Rows, next.Rows.ToDictionary(row => row.Key));
        Assert.HasCount(50, changes);
        Assert.IsTrue(changes.All(change => change == NotifyCollectionChangedAction.Add));
        CollectionAssert.AreEqual(next.Rows.Select(row => row.Key).ToArray(), keys.ToArray());

        changes.Clear();
        var reordered = InboxSelectors.Group([Row(90), Row(1), Row(2), Row(3)], Now, DateGroup.None);
        InboxSelectors.UpdateKeys(keys, reordered.Rows, reordered.Rows.ToDictionary(row => row.Key));
        Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, changes);
        CollectionAssert.AreEqual(reordered.Rows.Select(row => row.Key).ToArray(), keys.ToArray());
    }

    [TestMethod]
    public void AutoPagingRequiresScrollingNearTheLastThreadAndIgnoresPendingHeaders()
    {
        var pending = DateGroup.Today | DateGroup.Yesterday | DateGroup.EarlierThisWeek |
            DateGroup.EarlierThisMonth | DateGroup.Older;
        Assert.IsNull(InboxSelectors.Group([], Now, pending).PageAnchor(1, 4));
        Assert.IsNull(InboxSelectors.Group([Row(1)], Now, pending).PageAnchor(0, 5));
        var list = InboxSelectors.Group(Enumerable.Range(1, 50).Select(i => Row(i)).ToArray(), Now, pending);
        Assert.IsNull(list.PageAnchor(0, 52));
        Assert.IsNull(list.PageAnchor(31, 41));
        Assert.AreEqual("50", list.PageAnchor(38, 47));
        Assert.AreEqual("50", list.PageAnchor(43, 53));
        Assert.IsNull(list.PageAnchor(60, 68));
    }

    [TestMethod]
    public void OnlyVisibleAndNearbyUnresolvedThreadsNeedPreviewData()
    {
        var rows = Enumerable.Range(1, 2000).Select(n => Row(n)).ToArray();
        rows[12] = rows[12] with { DetailsUnavailable = true };
        rows[13] = rows[13] with { Details = new(SubjectState.Open, "alex", false, CheckStatus.None, 0, [], null) };
        var list = InboxSelectors.Group(rows, Now, DateGroup.Yesterday);
        Assert.IsEmpty(list.Nearby(-1, -1));
        Assert.IsEmpty(list.Nearby(2020, 2028));
        Assert.HasCount(10, list.Nearby(0, 7));
        Assert.HasCount(11, list.Nearby(1400, 1405));
        CollectionAssert.AreEqual(new[] { 10, 11, 12, 15, 16, 17, 18 },
            list.Nearby(12, 15).Select(t => t.Number).ToArray());
        Assert.HasCount(2, list.Nearby(2001, 2001));
    }

    [TestMethod]
    public void PendingHeadersStayInPlaceWhenTheirContentsArrive()
    {
        var pending = DateGroup.Today | DateGroup.Yesterday;
        var empty = InboxSelectors.Group([], Now, pending);
        CollectionAssert.AreEqual(new[] { "group-Today", "group-Yesterday" }, empty.Rows.Select(r => r.Key).ToArray());
        var arrived = InboxSelectors.Group([Row(1), Row(2, 1)], Now, DateGroup.None);
        CollectionAssert.AreEqual(new[] { "group-Today", "1", "group-Yesterday", "2" },
            arrived.Rows.Select(r => r.Key).ToArray());
        Assert.HasCount(2, arrived.Matches);
    }

    [TestMethod]
    public void UnresolvedFilterMatchesKeepTheirHeadersUntilTheirStateIsKnown()
    {
        var today = DateOnly.FromDateTime(Now.LocalDateTime);
        var firstDay = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var filter = new ThreadFilters(Repository: "org/repo", Status: StatusFilter.Open);
        NotificationThread[] rows = [Row(1), Row(2, 1), Row(3, 8) with { DetailsUnavailable = true },
            Row(4, 20) with { Repository = "other/project" }];
        var candidates = filter.DetailCandidates(rows, InboxSection.Inbox);
        var pending = ThreadGroup.AwaitingDetails(candidates, today, firstDay, TimeZoneInfo.Local);
        Assert.AreEqual(DateGroup.Today | DateGroup.Yesterday, pending);
        var list = InboxSelectors.Group([], Now, pending);
        Assert.HasCount(2, list.Rows);
        Assert.IsTrue(list.Rows.All(r => r.Header?.IsLoading == true));

        rows[0] = rows[0] with { Details = new(SubjectState.Open, "alex", false, CheckStatus.None, 0, [], null) };
        pending = ThreadGroup.AwaitingDetails(filter.DetailCandidates(rows, InboxSection.Inbox),
            today, firstDay, TimeZoneInfo.Local);
        Assert.AreEqual(DateGroup.Yesterday, pending);
        var matches = ThreadSearch.Filter(rows, InboxSection.Inbox, filter);
        var results = InboxSelectors.Group(matches, Now, pending);
        Assert.HasCount(1, results.Matches);
        Assert.IsFalse(results.Rows[0].Header!.IsLoading);
        Assert.IsTrue(results.Rows[^1].Header!.IsLoading);
    }
}
