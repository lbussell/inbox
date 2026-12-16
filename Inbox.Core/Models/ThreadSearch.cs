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
}

public static class ThreadSearch
{
    public static IReadOnlyList<NotificationThread> Filter(
        IReadOnlyList<NotificationThread> threads, InboxSection section, ThreadFilters filters)
    {
        var query = filters.Query.Trim();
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
        return thread.Title.Contains(query, comparison) ||
            thread.Key.Contains(query, comparison) ||
            thread.Reference.Contains(query, comparison) ||
            thread.Details?.Author?.Contains(query.TrimStart('@'), comparison) == true ||
            thread.Summary.Contains(query, comparison);
    }
}
