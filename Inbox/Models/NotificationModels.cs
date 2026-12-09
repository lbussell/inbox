namespace Inbox.Models;

public enum NotificationSource
{
    Email,
    GitHub,
    Teams,
    Calendar,
    SharePoint,
}

public enum InboxFilter
{
    All = 0,
    Archived = 1,
}

public enum ActivitySortOrder
{
    Chronological = 0,
    NewestFirst = 1,
}

public sealed record Participant(
    string DisplayName,
    string Handle);

public sealed record ActivityEvent(
    string Id,
    NotificationSource Source,
    Participant Actor,
    DateTimeOffset Timestamp,
    string Headline,
    string Body);

public sealed record NotificationThread(
    string Id,
    string Title,
    NotificationSource[] Sources,
    ActivityEvent[] Activities,
    DateTimeOffset LastActivityAt,
    bool IsArchived,
    bool IsMuted)
{
    private string? _summaryPreview;

    public string SummaryPreview => _summaryPreview ??= BuildSummaryPreview(Activities);

    private static string BuildSummaryPreview(ActivityEvent[] activities)
    {
        ActivityEvent? latest = null;
        foreach (var item in activities)
        {
            if (latest is null || item.Timestamp > latest.Timestamp)
            {
                latest = item;
            }
        }

        if (latest is null) return "";
        var singleLine = string.Join(" ", latest.Body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return $"{latest.Actor.DisplayName}: {singleLine}";
    }
}
