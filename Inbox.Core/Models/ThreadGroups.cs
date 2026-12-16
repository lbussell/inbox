namespace Inbox.Models;

[Flags]
public enum DateGroup { None = 0, Today = 1, Yesterday = 2, EarlierThisWeek = 4, EarlierThisMonth = 8, Older = 16 }

public sealed record ThreadGroup(DateGroup Group, IReadOnlyList<NotificationThread> Threads)
{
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
        DateOnly today, DayOfWeek firstDayOfWeek, TimeZoneInfo zone)
    {
        return threads.GroupBy(thread =>
        {
            var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(thread.LastActivityAt, zone).DateTime);
            return Classify(date, today, firstDayOfWeek).Group;
        }).Select(group => new ThreadGroup(group.Key, group.ToArray())).ToArray();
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
