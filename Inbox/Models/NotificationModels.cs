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

public enum ActivityEventKind
{
    Standard = 0,
    Approved = 1,
    CheckPassed = 2,
    CheckFailed = 3,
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
    string Body,
    ActivityEventKind Kind = ActivityEventKind.Standard);

public sealed record NotificationThread(
    string Id,
    string Title,
    NotificationSource[] Sources,
    ActivityEvent[] Activities,
    DateTimeOffset LastActivityAt,
    bool IsArchived,
    bool IsMuted)
{
    public string SummaryPreview
    {
        get
        {
            var latest = Activities.OrderByDescending(a => a.Timestamp).FirstOrDefault();
            if (latest is null) return "";
            var singleLine = string.Join(" ", latest.Body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return $"{latest.Actor.DisplayName}: {singleLine}";
        }
    }
}
