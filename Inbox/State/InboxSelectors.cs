using Inbox.Models;
using System.Globalization;

namespace Inbox.State;

internal sealed record InboxRow(ThreadGroup Group, NotificationThread? Thread = null)
{
    public string Key => Thread?.Id ?? $"group-{Group.Group}";
}

internal sealed record InboxList(
    IReadOnlyList<InboxRow> Rows,
    IReadOnlyList<NotificationThread> Visible,
    int Total,
    int GroupCount,
    bool HasMoreGroups,
    DateGroup Collapsed);

internal static class InboxSelectors
{
    // One flat, virtualized list keeps all headers and their rows on a single
    // scroll surface. Collapsing a group only changes local presentation.
    public static InboxList Group(IReadOnlyList<NotificationThread> matches, DateTimeOffset now, DateGroup collapsed,
        int groupLimit)
    {
        var groups = ThreadGroup.ByDate(matches, DateOnly.FromDateTime(now.LocalDateTime),
            CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek, TimeZoneInfo.Local);
        var shown = groups.Take(groupLimit);
        var total = shown.Sum(g => g.Threads.Count);
        var rows = new List<InboxRow>(total + groups.Count);
        var visible = new List<NotificationThread>(total);
        foreach (var group in shown)
        {
            rows.Add(new InboxRow(group));
            if (collapsed.HasFlag(group.Group)) continue;
            foreach (var thread in group.Threads)
            {
                rows.Add(new InboxRow(group, thread));
                visible.Add(thread);
            }
        }
        return new InboxList(rows, visible, total, groups.Count, groups.Count > groupLimit, collapsed);
    }

    public static string CountLabel(int count) => count == 1 ? "1 notification" : $"{count:N0} notifications";

    public static NotificationThread? Select(
        IReadOnlyList<NotificationThread> visible, string? requestedId) =>
        visible.FirstOrDefault(t => t.Id == requestedId) ?? visible.FirstOrDefault();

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
