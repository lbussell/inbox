using System.Globalization;

namespace Inbox.UI.Shared;

/// <summary>
/// Culture-aware relative and absolute timestamp formatting.
/// </summary>
internal static class RelativeTime
{
    public static string FormatShort(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var localTs = timestamp.ToLocalTime();
        var localNow = now.ToLocalTime();
        var diff = localNow - localTs;

        if (diff.TotalMinutes < 1) return "now";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}m";
        if (localTs.Date == localNow.Date) return $"{(int)diff.TotalHours}h";
        if (localTs.Date == localNow.Date.AddDays(-1)) return "Yesterday";
        if (diff.TotalDays < 7) return localTs.ToString("ddd", CultureInfo.CurrentCulture);
        return localTs.ToString("MMM d", CultureInfo.CurrentCulture);
    }

    public static string FormatAccessible(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var localTs = timestamp.ToLocalTime();
        var localNow = now.ToLocalTime();
        var diff = localNow - localTs;

        if (diff.TotalMinutes < 1) return "Just now";
        if (diff.TotalMinutes < 60)
        {
            var mins = (int)diff.TotalMinutes;
            return mins == 1 ? "1 minute ago" : $"{mins} minutes ago";
        }
        if (localTs.Date == localNow.Date)
        {
            var hrs = (int)diff.TotalHours;
            return hrs == 1 ? "1 hour ago" : $"{hrs} hours ago";
        }
        if (localTs.Date == localNow.Date.AddDays(-1))
        {
            return $"Yesterday at {localTs.ToString("t", CultureInfo.CurrentCulture)}";
        }
        if (diff.TotalDays < 7)
        {
            var culture = CultureInfo.CurrentCulture;
            return $"{localTs.ToString("dddd", culture)}, {localTs.ToString("M", culture)}";
        }
        return localTs.ToString("M", CultureInfo.CurrentCulture);
    }

    public static string FormatDayGroup(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var localTs = timestamp.ToLocalTime();
        var localNow = now.ToLocalTime();

        if (localTs.Date == localNow.Date) return "Today";
        if (localTs.Date == localNow.Date.AddDays(-1)) return "Yesterday";
        if ((localNow.Date - localTs.Date).TotalDays < 7)
        {
            return localTs.ToString("dddd, MMM d", CultureInfo.CurrentCulture);
        }
        return localTs.ToString("D", CultureInfo.CurrentCulture);
    }

    public static string FormatTimeOfDay(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

    public static string FormatFullDateTime(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
}
