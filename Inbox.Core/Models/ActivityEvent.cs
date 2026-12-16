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
    string ActionText,
    string Body,
    Uri? ActorUrl = null,
    Uri? Url = null,
    string? Target = null)
{
    public string Headline => string.IsNullOrEmpty(Target) ? ActionText : $"{ActionText} {Target}";
}

public sealed record ActivitySummary(ActivityKind Kind, DateTimeOffset Timestamp, string? Actor, string? ReviewState = null)
{
    public string? Label => Kind switch
    {
        ActivityKind.Review when ReviewState == "APPROVED" => By("approved", "Approved"),
        ActivityKind.Review when ReviewState == "CHANGES_REQUESTED" => By("requested changes", "Changes requested"),
        ActivityKind.Review when ReviewState == "DISMISSED" => "Review dismissed",
        ActivityKind.Review => By("reviewed", "Reviewed"),
        ActivityKind.Comment => By("commented", "New comment"),
        ActivityKind.Commit => By("committed", "New commit"),
        ActivityKind.Merged => By("merged", "Pull request merged"),
        ActivityKind.Closed => By("closed", "Closed"),
        ActivityKind.Reopened => By("reopened", "Reopened"),
        ActivityKind.Ready => By("marked ready for review", "Ready for review"),
        ActivityKind.Draft => By("converted to draft", "Converted to draft"),
        _ => null,
    };

    private string By(string verb, string fallback) => string.IsNullOrWhiteSpace(Actor) ? fallback : $"{Actor} {verb}";
}

public sealed record TimelinePage(IReadOnlyList<ActivityEvent> Events, string? EarlierCursor);
