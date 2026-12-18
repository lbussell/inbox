using System.Collections.ObjectModel;
using System.Globalization;
using Inbox.Models;

namespace Inbox.State;

internal sealed record InboxRow(ThreadGroup? Header, NotificationThread? Thread = null)
{
    public string Key => Thread?.Id ?? $"group-{Header!.Group}";
}

internal sealed record InboxList(IReadOnlyList<InboxRow> Rows, IReadOnlyList<NotificationThread> Matches)
{
    // Only a scrolled viewport should advance automatically. Pending date
    // headers after the last notification don't count towards the distance.
    public string? PageAnchor(int first, int last)
    {
        if (first <= 0 || first > last || first >= Rows.Count || Matches.Count == 0) return null;
        for (var i = Rows.Count - 1; i > last + 3; i--)
            if (Rows[i].Thread != null) return null;
        return Matches[^1].Id;
    }

    public IReadOnlyList<NotificationThread> Nearby(int first, int last)
    {
        var nearby = new List<NotificationThread>();
        if (first < 0 || last < first || first >= Rows.Count) return nearby;
        for (var i = Math.Max(0, first - 2); i < Rows.Count && i <= last + 3; i++)
            if (Rows[i].Thread is { NeedsDetails: true } thread) nearby.Add(thread);
        return nearby;
    }
}

internal static class InboxSelectors
{
    // GitHub can return recently updated threads on older pages. Narrow the
    // existing index by the date shown on each row so Yesterday and the same
    // heading in Last 30 days always agree, even during background paging.
    public static NotificationRange IndexFor(NotificationRange current, NotificationRange selection, DateOnly today,
        DateOnly? indexedFrom)
    {
        if (current == selection) return current;
        var (start, end) = current.Dates(today);
        var (first, last) = selection.Dates(today);
        return first >= start && first >= indexedFrom && last <= end ? current : selection;
    }

    public static IReadOnlyList<NotificationThread> WithinDates(IReadOnlyList<NotificationThread> threads,
        NotificationRange selection, DateOnly today)
    {
        var (first, last) = selection.Dates(today);
        return threads.Where(thread =>
        {
            var date = DateOnly.FromDateTime(thread.LastActivityAt.LocalDateTime);
            return date >= first && date <= last;
        }).ToArray();
    }

    public static InboxList Group(IReadOnlyList<NotificationThread> matches, DateTimeOffset now, DateGroup pending)
    {
        var groups = ThreadGroup.ByDate(matches, DateOnly.FromDateTime(now.LocalDateTime),
            CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek, TimeZoneInfo.Local, pending);
        var rows = new List<InboxRow>(matches.Count + groups.Count);
        foreach (var group in groups)
        {
            rows.Add(new InboxRow(group));
            foreach (var thread in group.Threads)
                rows.Add(new InboxRow(null, thread));
        }
        return new InboxList(rows, matches);
    }

    public static string CountLabel(int count) => count == 1 ? "1 notification" : $"{count:N0} notifications";

    // Publish only structural changes to the WinUI items source. A summary or
    // timestamp update leaves the item, its selection and its container intact.
    public static void UpdateKeys(ObservableCollection<string> keys, IReadOnlyList<InboxRow> rows,
        IReadOnlyDictionary<string, InboxRow> target)
    {
        for (var i = keys.Count - 1; i >= 0; i--)
            if (!target.ContainsKey(keys[i])) keys.RemoveAt(i);

        HashSet<string>? survivors = null;
        for (var i = 0; i < rows.Count; i++)
        {
            var key = rows[i].Key;
            if (i < keys.Count && keys[i] == key) continue;
            survivors ??= keys.ToHashSet();
            if (survivors.Contains(key)) keys.Move(keys.IndexOf(key), i);
            else keys.Insert(i, key);
        }
    }

    public static string? AfterRemoval(IReadOnlyList<NotificationThread> visible, string removedId)
    {
        if (visible.Count < 2) return null;
        for (var i = 0; i < visible.Count; i++)
        {
            if (visible[i].Id == removedId)
                return visible[i + 1 < visible.Count ? i + 1 : i - 1].Id;
        }
        return null;
    }
}
