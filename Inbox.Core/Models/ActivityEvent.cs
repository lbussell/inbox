namespace Inbox.Models;

public enum ActivitySortOrder { Chronological, NewestFirst }

public enum ActivityKind
{
    Opened, Comment, Review, Commit, Closed, Reopened, Merged, Draft, Ready,
}

public sealed record ActivityEvent(
    string Id,
    ActivityKind Kind,
    string Actor,
    DateTimeOffset Timestamp,
    string Headline,
    string Body);

public sealed record TimelinePage(IReadOnlyList<ActivityEvent> Events, string? EarlierCursor);
