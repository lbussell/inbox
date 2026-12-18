using System.Globalization;

namespace Inbox.Models;

/// <summary>
/// Culture-aware relative and absolute timestamp formatting.
/// </summary>
public static class RelativeTime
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
        if (localTs.Year != localNow.Year) return localTs.ToString("MMM d, yyyy", CultureInfo.CurrentCulture);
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
        if (localTs.Year != localNow.Year) return localTs.ToString("D", CultureInfo.CurrentCulture);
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
        return localTs.ToString(localTs.Year == localNow.Year ? "dddd, MMM d" : "dddd, MMM d, yyyy",
            CultureInfo.CurrentCulture);
    }

    public static string FormatAge(DateTimeOffset timestamp, DateTimeOffset now, bool compact = false)
    {
        var elapsed = now - timestamp;
        if (elapsed.TotalMinutes < 1) return "just now";
        if (elapsed.TotalMinutes < 60) return Ago((int)elapsed.TotalMinutes, "minute");
        if (elapsed.TotalHours < 24) return Ago((int)elapsed.TotalHours, "hour");
        if (elapsed.Days < 7) return Ago(elapsed.Days, "day");
        if (elapsed.Days < 30) return Ago(elapsed.Days / 7, "week");
        var local = timestamp.ToLocalTime();
        return "on " + local.ToString(local.Year == now.ToLocalTime().Year ? "MMM d" : "MMM d, yyyy",
            CultureInfo.CurrentCulture);

        string Ago(int count, string unit) => compact ? $"{count}{unit[0]} ago" :
            $"{count} {unit}{(count == 1 ? "" : "s")} ago";
    }

    public static string FormatTimeOfDay(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);

    public static string FormatFullDateTime(DateTimeOffset timestamp)
    {
        var local = timestamp.ToLocalTime();
        return local.Year == DateTime.Now.Year
            ? $"{local:dddd, MMM d} at {local:t}"
            : local.ToString("f", CultureInfo.CurrentCulture);
    }
}
