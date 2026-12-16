namespace Inbox.Models;

public enum StatusFilter { Any, Open, Draft, Closed, Merged, ChecksFailed }
public enum ReasonFilter { Any, Assigned, Author, Mentioned, ReviewRequested, Participating }

public sealed record ThreadFilters(
    string? Repository = null,
    ThreadKind? Kind = null,
    StatusFilter Status = StatusFilter.Any,
    ReasonFilter Reason = ReasonFilter.Any,
    string Query = "")
{
    public static readonly ThreadFilters Empty = new();
    // Pause at the author prefix without fetching or matching an entire month.
    internal string SearchText => Query.Trim() switch { "@" => "", var query => query };
    public bool IsActive => Repository != null || Kind != null || Status != StatusFilter.Any ||
        Reason != ReasonFilter.Any || SearchText.Length != 0;
    private bool ByAuthor => SearchText.StartsWith('@');
    public bool NeedsDetails => Status != StatusFilter.Any || ByAuthor;
    public IReadOnlyList<NotificationThread> DetailCandidates(IReadOnlyList<NotificationThread> threads, InboxSection section)
    {
        if (!NeedsDetails) return [];
        var prOnly = Status is StatusFilter.Draft or StatusFilter.Merged or StatusFilter.ChecksFailed;
        if (prOnly && Kind == ThreadKind.Issue) return [];
        return ThreadSearch.Filter(threads, section, this with
        {
            Kind = prOnly ? ThreadKind.PullRequest : Kind,
            Status = StatusFilter.Any,
            Query = ByAuthor ? "" : Query,
        });
    }
}

public static class ThreadSearch
{
    public static IReadOnlyList<NotificationThread> Filter(
        IReadOnlyList<NotificationThread> threads, InboxSection section, ThreadFilters filters)
    {
        var query = filters.SearchText;
        return threads.Where(t => t.Section == section &&
                (filters.Repository == null || t.Repository.Equals(filters.Repository, StringComparison.OrdinalIgnoreCase)) &&
                (filters.Kind == null || t.Kind == filters.Kind) &&
                MatchesStatus(t, filters.Status) &&
                MatchesReason(t, filters.Reason) &&
                (query.Length == 0 || MatchesText(t, query)))
            .OrderByDescending(t => t.LastActivityAt)
            .ToArray();
    }

    private static bool MatchesStatus(NotificationThread t, StatusFilter filter) => filter switch
    {
        StatusFilter.Open => t.IsOpen,
        StatusFilter.Draft => t.State == SubjectState.Draft,
        StatusFilter.Closed => !t.IsOpen && t.State is not (SubjectState.Unknown or SubjectState.Merged),
        StatusFilter.Merged => t.State == SubjectState.Merged,
        StatusFilter.ChecksFailed => t.Details?.Checks == CheckStatus.Failed,
        _ => true,
    };

    private static bool MatchesReason(NotificationThread t, ReasonFilter filter) => filter switch
    {
        ReasonFilter.Assigned => t.Reason == "assign",
        ReasonFilter.Author => t.Reason == "author",
        ReasonFilter.Mentioned => t.Reason is "mention" or "team_mention",
        ReasonFilter.ReviewRequested => t.Reason == "review_requested",
        ReasonFilter.Participating => t.Reason == "comment",
        _ => true,
    };

    private static bool MatchesText(NotificationThread thread, string query)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        // Opening a title search should never require resolving a month's worth
        // of authors. The @ prefix explicitly requests GitHub author metadata.
        if (query.StartsWith('@'))
            return query.Length > 1 && thread.Details?.Author?.Contains(query[1..], comparison) == true;
        return thread.Title.Contains(query, comparison) ||
            thread.Key.Contains(query, comparison) ||
            thread.Reference.Contains(query, comparison);
    }
}
