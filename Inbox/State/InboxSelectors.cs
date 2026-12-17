using System.Collections.ObjectModel;
using System.Globalization;
using Inbox.Models;

namespace Inbox.State;

internal sealed record InboxRow(ThreadGroup? Header, NotificationThread? Thread = null)
{
    public string Key => Thread?.Id ?? $"group-{Header!.Group}";
}

internal sealed record InboxList(
    IReadOnlyList<InboxRow> Rows,
    IReadOnlyList<NotificationThread> Visible,
    int Total,
    DateGroup Collapsed);

internal static class InboxSelectors
{
    // GitHub can return recently updated threads on older pages. Narrow the
    // existing index by the date shown on each row so Yesterday and the same
    // heading in Last 30 days always agree, even during background paging.
    public static NotificationRange IndexFor(NotificationRange current, NotificationRange selection, DateOnly today)
    {
        if (current == selection) return current;
        var (start, end) = current.Dates(today);
        var (first, last) = selection.Dates(today);
        return first >= start && last <= end ? current : selection;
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

    // One flat, virtualized list keeps all headers and their rows on a single
    // scroll surface. Collapsing a group only changes local presentation.
    public static InboxList Group(IReadOnlyList<NotificationThread> matches, DateTimeOffset now, DateGroup collapsed,
        DateGroup pending)
    {
        var groups = ThreadGroup.ByDate(matches, DateOnly.FromDateTime(now.LocalDateTime),
            CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek, TimeZoneInfo.Local, pending);
        var total = matches.Count;
        var rows = new List<InboxRow>(total + groups.Count);
        var visible = new List<NotificationThread>(total);
        foreach (var group in groups)
        {
            rows.Add(new InboxRow(group));
            if (collapsed.HasFlag(group.Group)) continue;
            foreach (var thread in group.Threads)
            {
                rows.Add(new InboxRow(null, thread));
                visible.Add(thread);
            }
        }
        return new InboxList(rows, visible, total, collapsed);
    }

    public static string CountLabel(int count) => count == 1 ? "1 notification" : $"{count:N0} notifications";

    // A metadata refresh has no structural cost. A section toggle only inserts
    // or removes its children. Never clear the source or replace the headers.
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
