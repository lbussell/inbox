namespace Inbox.Models;

public enum ActivitySortOrder { Chronological, NewestFirst }

public enum ActivityKind
{
    Opened, Comment, Review, Commit, Closed, Reopened, Merged, Draft, Ready,
}

public sealed record CommitAuthor(string Name, Uri? ProfileUrl, Uri? AvatarUrl);

public sealed record CommitCredits(IReadOnlyList<CommitAuthor> Authors, int TotalCount)
{
    public int Remaining => Math.Max(0, TotalCount - Authors.Count);
    public string Label => string.Join(", ", Authors.Select(a => a.Name)) +
        (Remaining == 0 ? "" : $" and {Remaining} more");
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
    string? Target = null,
    Uri? AvatarUrl = null,
    string? ReviewState = null,
    string? CommitSha = null,
    CommitCredits? Credits = null)
{
    public string Headline => string.IsNullOrEmpty(Target) ? ActionText : $"{ActionText} {Target}";
}

public sealed record ActivitySummary(ActivityKind Kind, DateTimeOffset Timestamp, string? Actor,
    string? ReviewState = null, int ReviewComments = 0, string? Message = null)
{
    public string? Label => Kind switch
    {
        ActivityKind.Review when ReviewState == "DISMISSED" => "Review dismissed",
        ActivityKind.Review => ReviewLabel(),
        ActivityKind.Comment => By("commented", "New comment"),
        ActivityKind.Commit => By("committed", "New commit"),
        ActivityKind.Merged => By("merged", "Pull request merged"),
        ActivityKind.Closed => By("closed", "Closed"),
        ActivityKind.Reopened => By("reopened", "Reopened"),
        ActivityKind.Ready => By("marked ready for review", "Ready for review"),
        ActivityKind.Draft => By("converted to draft", "Converted to draft"),
        _ => null,
    };

    public static string ReviewAction(string? state, int count)
    {
        var comments = count == 1 ? "1 comment" : $"{count:N0} comments";
        var suffix = count > 0 ? $" with {comments}" : "";
        return state switch
        {
            "APPROVED" => "approved" + suffix,
            "CHANGES_REQUESTED" => "requested changes" + suffix,
            "DISMISSED" => "had their review dismissed",
            _ when count == 1 => "left 1 review comment",
            _ when count > 1 => $"left {count:N0} review comments",
            _ => "left feedback",
        };
    }

    private string ReviewLabel()
    {
        var action = ReviewAction(ReviewState, ReviewComments);
        return By(action, char.ToUpperInvariant(action[0]) + action[1..]);
    }

    private string By(string verb, string fallback) => string.IsNullOrWhiteSpace(Actor) ? fallback : $"{Actor} {verb}";
}

public sealed record TimelinePage(IReadOnlyList<ActivityEvent> Events, string? EarlierCursor);
