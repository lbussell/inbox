namespace Inbox.Models;

public enum InboxSection { Inbox, Read, Done }

public enum ThreadKind { Issue, PullRequest }

public enum SubjectState
{
    Unknown, Open, Reopened, Draft, Closed, Completed, NotPlanned, Duplicate, Merged,
}

public enum CheckStatus { None, Pending, Passed, Failed }

public sealed record SubjectDetails(
    SubjectState State,
    string? Author,
    bool IsLocked,
    CheckStatus Checks,
    int CommentCount,
    IReadOnlyList<DateTimeOffset> RecentComments,
    string? ReviewDecision,
    string? Title = null);

/// <summary>One GitHub issue or PR. Id is the notification thread ID, not the issue number.</summary>
public sealed record NotificationThread(
    string Id,
    string Repository,
    int Number,
    ThreadKind Kind,
    string NotificationTitle,
    DateTimeOffset LastActivityAt,
    DateTimeOffset? LastReadAt,
    InboxSection Section,
    string Reason,
    SubjectDetails? Details = null,
    string? NewActivity = null)
{
    public string Title => Details?.Title ?? NotificationTitle;
    public string Key => $"{Repository}#{Number}";
    public string Reference => $"{Repository} #{Number}";
    public string KindLabel => Kind == ThreadKind.Issue ? "Issue" : "Pull request";
    public Uri Url => new($"https://github.com/{Repository}/{(Kind == ThreadKind.Issue ? "issues" : "pull")}/{Number}");
    public bool DetailsUnavailable { get; init; }
    public bool NeedsDetails => Details == null && !DetailsUnavailable;
    public SubjectState State => Details?.State ?? SubjectState.Unknown;
    public bool IsOpen => State is SubjectState.Open or SubjectState.Reopened or SubjectState.Draft;
    public string StateLabel => State switch
    {
        SubjectState.NotPlanned => "Closed as not planned",
        SubjectState.Duplicate => "Closed as duplicate",
        SubjectState.Unknown => NeedsDetails ? "Loading state…" : "State unavailable",
        _ => State.ToString(),
    };

    public string ReasonLabel => Reason switch
    {
        "assign" => "Assigned to you",
        "author" => "You opened this",
        "ci_activity" => "Checks updated",
        "comment" => "Participating",
        "manual" => "Subscribed",
        "mention" => "Mentioned you",
        "team_mention" => "Mentioned your team",
        "review_requested" => "Review requested",
        "state_change" => "State changed",
        "subscribed" => "Watching",
        _ => "Updated",
    };

    public string Summary => NewActivity ?? ReasonLabel;

    // The notification reason describes why the viewer is subscribed. It does not
    // necessarily describe the event that brought a read or done thread back.
    internal NotificationThread WithActivitySince(NotificationThread? previous)
    {
        if (Section != InboxSection.Inbox)
            return this with { NewActivity = null };

        if (previous is { Section: InboxSection.Inbox } &&
            previous.LastActivityAt == LastActivityAt && previous.Details == Details)
            return this with { NewActivity = previous.NewActivity };

        var baseline = LastReadAt;
        if (previous is { Section: not InboxSection.Inbox } && (baseline == null || baseline < previous.LastActivityAt))
            baseline = previous.LastActivityAt;
        string? activity = null;
        if (Details is { } details)
        {
            var comments = baseline is null ? 0 : details.RecentComments.Count(t => t > baseline);
            var lowerBound = comments == details.RecentComments.Count && details.CommentCount > comments;
            if (previous is { Section: not InboxSection.Inbox, Details: { } prior } &&
                baseline == previous.LastActivityAt &&
                details.CommentCount - prior.CommentCount >= comments)
            {
                comments = details.CommentCount - prior.CommentCount;
                lowerBound = false;
            }

            activity = details switch
            {
                { Checks: CheckStatus.Failed } when IsOpen &&
                    (previous?.Details?.Checks != CheckStatus.Failed || comments == 0) => "Checks failed",
                { State: SubjectState.Merged } when previous is { IsOpen: true } => "Pull request merged",
                { State: SubjectState.Reopened } when previous is { IsOpen: false } => "Issue reopened",
                _ when comments > 0 => $"{comments}{(lowerBound ? "+" : "")} new comment{(comments == 1 && !lowerBound ? "" : "s")}",
                _ when previous is { Details: not null } && previous.State != State => StateLabel,
                { ReviewDecision: "CHANGES_REQUESTED" } when IsOpen => "Changes requested",
                { ReviewDecision: "APPROVED" } when IsOpen => "Approved",
                { Checks: CheckStatus.Passed } when Reason == "ci_activity" => "Checks passed",
                _ => null,
            };
        }

        return this with { NewActivity = activity ?? (baseline is not null ? "New activity" : null) };
    }
}
