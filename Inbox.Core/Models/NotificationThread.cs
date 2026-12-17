namespace Inbox.Models;

public enum InboxSection { Inbox, Read, Done }

public enum ThreadKind { Issue, PullRequest }

public enum SubjectState
{
    Unknown, Open, Reopened, Draft, Closed, Completed, NotPlanned, Duplicate, Merged,
}

public enum CheckStatus { None, Pending, Passed, Failed }

public sealed record BranchReference(string Label, Uri? Url);

/// <summary>Metadata returned with the opening post, outside the sidebar's batched query.</summary>
public sealed record ConversationInfo(Uri? AuthorUrl, Uri? AvatarUrl,
    BranchReference? Base, BranchReference? Head, int? Additions, int? Deletions);

public sealed record SubjectDetails(
    SubjectState State,
    string? Author,
    bool IsLocked,
    CheckStatus Checks,
    int CommentCount,
    IReadOnlyList<DateTimeOffset> RecentComments,
    string? ReviewDecision,
    string? Title = null,
    DateTimeOffset? CreatedAt = null,
    ActivitySummary? LatestActivity = null,
    ConversationInfo? Conversation = null);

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
    public Uri RepositoryUrl => new($"https://github.com/{Repository}");
    public Uri ChecksUrl => Kind == ThreadKind.PullRequest ? new Uri($"{Url}/checks") : Url;
    public Uri FilesUrl => Kind == ThreadKind.PullRequest ? new Uri($"{Url}/files") : Url;
    public bool IsNewThread => Section == InboxSection.Inbox && (LastReadAt == null || Details?.CreatedAt > LastReadAt);
    public bool IsNewActivity(ActivityEvent activity) => Section == InboxSection.Inbox &&
        (IsNewThread || activity.Timestamp > LastReadAt);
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
    public ActivitySummary? Preview => Section == InboxSection.Inbox &&
        Details?.LatestActivity is { } item && (LastReadAt == null || item.Timestamp > LastReadAt) &&
        (item.Kind == ActivityKind.Review || !string.IsNullOrWhiteSpace(item.Message))
            ? item : null;

    // Keep an independent signal (a failed check or a count) on its own line.
    // The caller supplies the plain-text version of the latest Markdown body.
    public string FormatPreview(string? message)
    {
        if (Preview is not { Label: { } label } latest) return Summary;
        var context = Summary == label ? null : Summary;
        var content = string.IsNullOrWhiteSpace(message) ? label : latest.Kind switch
        {
            ActivityKind.Comment when !string.IsNullOrWhiteSpace(latest.Actor) => $"{latest.Actor}: {message}",
            ActivityKind.Comment => message,
            ActivityKind.Commit => $"{label} “{message}”",
            _ => $"{label}\n{message}",
        };
        return context == null ? content : $"{context}\n{content}";
    }

    internal NotificationThread WithActivitySince(NotificationThread? previous)
    {
        // Completed notifications can lack last_read_at. Use the same known
        // read time for the sidebar summary, the thread label and every event.
        var readAt = LastReadAt ?? previous?.LastReadAt;
        if (previous?.LastReadAt > readAt) readAt = previous.LastReadAt;
        if (Section == InboxSection.Inbox && previous is { Section: not InboxSection.Inbox } &&
            (readAt == null || readAt < previous.LastActivityAt))
            readAt = previous.LastActivityAt;
        var current = readAt == LastReadAt ? this : this with { LastReadAt = readAt };
        var summary = current.DescribeActivity(previous);
        return current.NewActivity == summary ? current : current with { NewActivity = summary };
    }

    // The notification reason describes why the viewer is subscribed. It does not
    // necessarily describe the event that brought a read or done thread back.
    private string? DescribeActivity(NotificationThread? previous)
    {
        if (Section != InboxSection.Inbox) return null;

        if (previous is { Section: InboxSection.Inbox } &&
            previous.LastActivityAt == LastActivityAt && previous.LastReadAt == LastReadAt && previous.Details == Details)
            return previous.NewActivity;

        var baseline = LastReadAt;
        string? activity = null;
        if (Details is { } details)
        {
            var comments = baseline is null ? 0 : details.RecentComments.Count(t => t > baseline);
            var lowerBound = comments > 0 && comments == details.RecentComments.Count && details.CommentCount > comments;
            if (previous is { Section: not InboxSection.Inbox, Details: { } prior } &&
                baseline == previous.LastActivityAt &&
                details.CommentCount - prior.CommentCount >= comments)
            {
                comments = details.CommentCount - prior.CommentCount;
                lowerBound = false;
            }

            var recent = details.LatestActivity;
            if (recent?.Timestamp <= baseline) recent = null;
            activity = details switch
            {
                { Checks: CheckStatus.Failed } when IsOpen &&
                    (previous?.Details?.Checks != CheckStatus.Failed || comments == 0) => "Checks failed",
                { Checks: CheckStatus.Passed } when Reason == "ci_activity" => "Checks passed",
                _ when recent is { Kind: not ActivityKind.Comment, Label: { } label } => label,
                { State: SubjectState.Merged } when previous is { IsOpen: true } => "Pull request merged",
                { State: SubjectState.Reopened } when previous is { IsOpen: false } => "Issue reopened",
                _ when recent?.Label != null && comments <= 1 && !lowerBound => recent.Label,
                _ when comments > 0 => $"{comments}{(lowerBound ? "+" : "")} new comment{(comments == 1 && !lowerBound ? "" : "s")}",
                _ when previous is { Details: not null } && previous.State != State => StateLabel,
                { ReviewDecision: "CHANGES_REQUESTED" } when IsOpen && baseline == null => "Changes requested",
                { ReviewDecision: "APPROVED" } when IsOpen && baseline == null => "Approved",
                { Author: { } author } when IsNewThread => $"Opened by {author}",
                _ => null,
            };
        }

        return activity ?? (baseline is not null ? "New activity" : null);
    }
}
