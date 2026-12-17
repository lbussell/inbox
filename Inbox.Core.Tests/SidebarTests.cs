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
        Assert.AreEqual(month, InboxSelectors.IndexFor(month, yesterday, today));
        Assert.AreEqual(month, InboxSelectors.IndexFor(month, week, today));
        Assert.AreEqual(quarter, InboxSelectors.IndexFor(month, quarter, today));
        var custom = new NotificationRange(Period.Custom, today.AddDays(-29), today.AddDays(-28));
        Assert.AreEqual(month, InboxSelectors.IndexFor(month, custom, today));
        Assert.AreEqual(custom, InboxSelectors.IndexFor(month, custom, today.AddDays(1)));
        Assert.AreEqual(month, InboxSelectors.IndexFor(custom, month, today));

        NotificationThread[] rows = [Row(1), Row(2, 1), Row(3, 6), Row(4, 7), Row(5, 1), Row(6, 28), Row(7, 29)];
        var dayRows = InboxSelectors.WithinDates(rows, yesterday, today);
        CollectionAssert.AreEqual(new[] { 2, 5 }, dayRows.Select(t => t.Number).ToArray());
        Assert.AreSame(rows[4], dayRows[1]);
        Assert.HasCount(4, InboxSelectors.WithinDates(rows, week, today));
        Assert.HasCount(2, InboxSelectors.WithinDates(rows, custom, today));
    }

    [TestMethod]
    public void LargeCalendarChangesKeepHeaderKeysAndNeverResetTheList()
    {
        var rows = Enumerable.Range(1, 250).Select(n => Row(n, n < 20 ? 0 : n < 200 ? 1 : 20)).ToArray();
        var expanded = InboxSelectors.Group(rows, Now, DateGroup.None, DateGroup.None);
        var collapsed = InboxSelectors.Group(rows, Now, DateGroup.Yesterday, DateGroup.None);
        Assert.HasCount(70, collapsed.Visible);
        Assert.AreEqual(250, collapsed.Total);
        var keys = new ObservableCollection<string>(expanded.Rows.Select(t => t.Key));
        var changes = new List<NotifyCollectionChangedEventArgs>();
        keys.CollectionChanged += (_, change) => changes.Add(change);

        Update(collapsed);
        Assert.HasCount(180, changes);
        Assert.IsTrue(changes.All(c => c.Action == NotifyCollectionChangedAction.Remove &&
            c.OldItems is [string key] && !key.StartsWith("group-")));
        changes.Clear();
        Update(expanded);
        Assert.HasCount(180, changes);
        Assert.IsTrue(changes.All(c => c.Action == NotifyCollectionChangedAction.Add));
        changes.Clear();
        var hydrated = rows.Select(t => t with { NewActivity = "Checks failed" }).ToArray();
        Update(InboxSelectors.Group(hydrated, Now, DateGroup.None, DateGroup.None));
        Assert.IsEmpty(changes);

        void Update(InboxList list)
        {
            InboxSelectors.UpdateKeys(keys, list.Rows, list.Rows.ToDictionary(r => r.Key));
            CollectionAssert.AreEqual(list.Rows.Select(r => r.Key).ToArray(), keys.ToArray());
        }
    }

    [TestMethod]
    public void PendingHeadersCanBeCollapsedBeforeTheirContentArrives()
    {
        var pending = DateGroup.Today | DateGroup.Yesterday;
        var list = InboxSelectors.Group([], Now, DateGroup.Yesterday, pending);
        var keys = new ObservableCollection<string>(list.Rows.Select(r => r.Key));
        CollectionAssert.AreEqual(new[] { "group-Today", "group-Yesterday" }, keys.ToArray());
        var arrived = InboxSelectors.Group([Row(1), Row(2, 1)], Now, DateGroup.Yesterday, DateGroup.None);
        InboxSelectors.UpdateKeys(keys, arrived.Rows, arrived.Rows.ToDictionary(r => r.Key));
        CollectionAssert.AreEqual(new[] { "group-Today", "1", "group-Yesterday" }, keys.ToArray());
        Assert.HasCount(1, arrived.Visible);
        Assert.AreEqual(2, arrived.Total);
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
        var list = InboxSelectors.Group([], Now, DateGroup.Yesterday, pending);
        Assert.HasCount(2, list.Rows);
        Assert.IsTrue(list.Rows.All(r => r.Header?.IsLoading == true));

        rows[0] = rows[0] with { Details = new(SubjectState.Open, "alex", false, CheckStatus.None, 0, [], null) };
        pending = ThreadGroup.AwaitingDetails(filter.DetailCandidates(rows, InboxSection.Inbox),
            today, firstDay, TimeZoneInfo.Local);
        Assert.AreEqual(DateGroup.Yesterday, pending);
        var matches = ThreadSearch.Filter(rows, InboxSection.Inbox, filter);
        var results = InboxSelectors.Group(matches, Now, DateGroup.Yesterday, pending);
        Assert.HasCount(1, results.Visible);
        Assert.IsFalse(results.Rows[0].Header!.IsLoading);
        Assert.IsTrue(results.Rows[^1].Header!.IsLoading);
    }

    [TestMethod]
    public void RefreshReordersThreadsWithoutResettingExistingRows()
    {
        var keys = new ObservableCollection<string>(["group-Today", "4", "5", "6", "group-Yesterday", "3"]);
        var changes = new List<NotifyCollectionChangedAction>();
        keys.CollectionChanged += (_, change) => changes.Add(change.Action);
        var next = InboxSelectors.Group([Row(3), Row(7), Row(4), Row(6)], Now, DateGroup.None, DateGroup.Yesterday);
        InboxSelectors.UpdateKeys(keys, next.Rows, next.Rows.ToDictionary(r => r.Key));
        CollectionAssert.AreEqual(new[] { "group-Today", "3", "7", "4", "6", "group-Yesterday" }, keys.ToArray());
        CollectionAssert.AreEquivalent(new[] { NotifyCollectionChangedAction.Move, NotifyCollectionChangedAction.Add,
            NotifyCollectionChangedAction.Remove }, changes);
    }
}
