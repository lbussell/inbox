namespace Inbox.Models;

/// <summary>Rows in display order, with a single read boundary even when it falls within a day.</summary>
public abstract record TimelineEntry(string Key)
{
    public sealed record Day(DateTime Date, string Label, bool First) : TimelineEntry($"day-{Date:yyyyMMdd}");
    public sealed record Divider(bool NewBelow) : TimelineEntry("last-read");
    public sealed record Event(ActivityEvent Activity, int Position, int Count, bool First, bool Last, bool IsNew,
        string TimeLabel)
        : TimelineEntry(Activity.Id);

    public static IReadOnlyList<TimelineEntry> Build(NotificationThread thread,
        IReadOnlyList<ActivityEvent> sorted, DateTimeOffset now)
    {
        var rows = new List<TimelineEntry>(sorted.Count + 8);
        for (var i = 0; i < sorted.Count; i++)
        {
            var item = sorted[i];
            var date = item.Timestamp.ToLocalTime().Date;
            var isNew = thread.IsNewActivity(item);
            var newDay = i == 0 || sorted[i - 1].Timestamp.ToLocalTime().Date != date;
            var boundary = i > 0 && thread.IsNewActivity(sorted[i - 1]) != isNew;
            if (boundary) rows.Add(new Divider(isNew));
            if (newDay) rows.Add(new Day(date, RelativeTime.FormatDayGroup(item.Timestamp, now), i == 0));
            var last = i == sorted.Count - 1 || sorted[i + 1].Timestamp.ToLocalTime().Date != date ||
                thread.IsNewActivity(sorted[i + 1]) != isNew;
            var time = item.Kind == ActivityKind.Commit
                ? RelativeTime.FormatAge(item.Timestamp, now, compact: true)
                : $"at {RelativeTime.FormatTimeOfDay(item.Timestamp)}";
            rows.Add(new Event(item, i + 1, sorted.Count, newDay || boundary, last, isNew, time));
        }
        return rows;
    }
}
