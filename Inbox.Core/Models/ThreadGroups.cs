namespace Inbox.Models;

[Flags]
public enum DateGroup { None = 0, Today = 1, Yesterday = 2, EarlierThisWeek = 4, EarlierThisMonth = 8, Older = 16 }

public sealed record ThreadGroup(DateGroup Group, IReadOnlyList<NotificationThread> Threads)
{
    public bool IsLoading { get; init; }

    public string Label => Group switch
    {
        DateGroup.Today => "Today",
        DateGroup.Yesterday => "Yesterday",
        DateGroup.EarlierThisWeek => "Earlier this week",
        DateGroup.EarlierThisMonth => "Earlier this month",
        _ => "Older",
    };

    /// <summary>Group an already newest-first list, assigning each thread exactly once.</summary>
    public static IReadOnlyList<ThreadGroup> ByDate(IReadOnlyList<NotificationThread> threads,
        DateOnly today, DayOfWeek firstDayOfWeek, TimeZoneInfo zone, DateGroup pending = DateGroup.None)
    {
        var grouped = threads.ToLookup(thread =>
        {
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(thread.LastActivityAt, zone).DateTime);
            return Classify(date, today, firstDayOfWeek).Group;
        });
        return Order.Where(g => grouped.Contains(g) || pending.HasFlag(g))
            .Select(g => new ThreadGroup(g, grouped[g].ToArray()) { IsLoading = pending.HasFlag(g) })
            .ToArray();
    }

    private static readonly DateGroup[] Order = [DateGroup.Today, DateGroup.Yesterday,
        DateGroup.EarlierThisWeek, DateGroup.EarlierThisMonth, DateGroup.Older];

    public static DateGroup AwaitingDetails(IEnumerable<NotificationThread> candidates,
        DateOnly today, DayOfWeek firstDayOfWeek, TimeZoneInfo zone)
    {
        var pending = DateGroup.None;
        foreach (var thread in candidates)
        {
            if (!thread.NeedsDetails) continue;
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(thread.LastActivityAt, zone).DateTime);
            pending |= Classify(date, today, firstDayOfWeek).Group;
        }
        return pending;
    }

    // Walk calendar boundaries rather than every day of a potentially long
    // custom range. A week that straddles two months still has a single header.
    public static DateGroup Pending(NotificationRange range, DateOnly today, DayOfWeek firstDayOfWeek,
        DateOnly? indexedFrom)
    {
        var (first, last) = range.Dates(today);
        if (indexedFrom <= first) return DateGroup.None;
        if (indexedFrom is { } date && date <= last) last = date.AddDays(-1);
        var result = DateGroup.None;
        while (last >= first)
        {
            var (group, start) = Classify(last, today, firstDayOfWeek);
            result |= group;
            if (start == null || start <= first) break;
            last = start.Value.AddDays(-1);
        }
        return result;
    }

    internal static (DateGroup Group, DateOnly? Start) Classify(DateOnly date, DateOnly today, DayOfWeek firstDayOfWeek)
    {
        if (date >= today) return (DateGroup.Today, today);
        if (date == today.AddDays(-1)) return (DateGroup.Yesterday, date);
        var week = today.AddDays(-((7 + (int)today.DayOfWeek - (int)firstDayOfWeek) % 7));
        if (date >= week) return (DateGroup.EarlierThisWeek, week);
        var month = new DateOnly(today.Year, today.Month, 1);
        if (date >= month) return (DateGroup.EarlierThisMonth, month);
        return (DateGroup.Older, null);
    }
}
