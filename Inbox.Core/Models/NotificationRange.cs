namespace Inbox.Models;

public enum Period { Last30Days, Today, Yesterday, Last7Days, Last90Days, Custom }

/// <summary>Presets follow the local calendar. A custom range includes both selected days.</summary>
public readonly record struct NotificationRange(Period Period = Period.Last30Days, DateOnly? From = null, DateOnly? Through = null)
{
    public string Label => Period switch
    {
        Period.Today => "Today",
        Period.Yesterday => "Yesterday",
        Period.Last7Days => "Last 7 days",
        Period.Last30Days => "Last 30 days",
        Period.Last90Days => "Last 90 days",
        Period.Custom when From == Through => $"{From:MMM d}",
        Period.Custom => $"{From:MMM d} – {Through:MMM d}",
        _ => throw new ArgumentOutOfRangeException(nameof(Period)),
    };

    public (DateOnly First, DateOnly Last) Dates(DateOnly today) => Period switch
    {
        Period.Today => (today, today),
        Period.Yesterday => (today.AddDays(-1), today.AddDays(-1)),
        Period.Last7Days => (today.AddDays(-6), today),
        Period.Last30Days => (today.AddDays(-29), today),
        Period.Last90Days => (today.AddDays(-89), today),
        Period.Custom when From is { } start && Through is { } end && start <= end && end <= today => (start, end),
        _ => throw new ArgumentException("Choose a start date on or before the end date, with no future days."),
    };

    public NotificationBounds Resolve(TimeProvider clock)
    {
        var zone = clock.LocalTimeZone;
        var (first, last) = Dates(DateOnly.FromDateTime(clock.GetLocalNow().DateTime));
        return new NotificationBounds(StartOfDay(first, zone), StartOfDay(last.AddDays(1), zone));
    }

    internal static DateTimeOffset StartOfDay(DateOnly date, TimeZoneInfo zone)
    {
        // Adjacent midnights may have different offsets or be in a DST gap.
        var local = date.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

public readonly record struct NotificationBounds(DateTimeOffset Start, DateTimeOffset End)
{
    public bool Contains(DateTimeOffset time) => time >= Start && time < End;

    public NotificationBounds LatestGroup(TimeProvider clock, DayOfWeek firstDayOfWeek)
    {
        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(End.AddTicks(-1), clock.LocalTimeZone).DateTime);
        var (_, first) = ThreadGroup.Classify(last, today, firstDayOfWeek);
        if (first == null) return this;
        var start = NotificationRange.StartOfDay(first.Value, clock.LocalTimeZone);
        return start <= Start ? this : this with { Start = start };
    }
}
