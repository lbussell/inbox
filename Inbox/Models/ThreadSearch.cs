namespace Inbox.Models;

/// <summary>
/// Single source of truth for thread filtering, query matching, and matching preview snippets.
/// </summary>
public static class ThreadSearch
{
    public static IReadOnlyList<NotificationThread> Filter(
        IReadOnlyList<NotificationThread> threads,
        InboxFilter filter,
        NotificationSource? sourceFilter,
        string searchQuery)
    {
        IEnumerable<NotificationThread> query = filter switch
        {
            InboxFilter.Archived => threads.Where(t => t.IsArchived),
            _ => threads.Where(t => !t.IsArchived),
        };

        if (sourceFilter is { } src)
        {
            query = query.Where(t => t.Sources.Contains(src));
        }

        var trimmed = searchQuery.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            query = query.Where(t => Matches(t, trimmed));
        }

        return query
            .OrderByDescending(t => t.LastActivityAt)
            .ToArray();
    }

    public static bool Matches(NotificationThread thread, string query)
    {
        if (thread.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var activity in thread.Activities)
        {
            if (MatchesActivity(activity, query))
            {
                return true;
            }
        }

        return false;
    }

    public static string GetPreviewText(NotificationThread thread, string trimmedQuery)
    {
        if (string.IsNullOrEmpty(trimmedQuery) ||
            thread.Title.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase) ||
            thread.SummaryPreview.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
        {
            return thread.SummaryPreview;
        }

        ActivityEvent? bestMatch = null;
        foreach (var activity in thread.Activities)
        {
            if (MatchesActivity(activity, trimmedQuery) &&
                (bestMatch is null || activity.Timestamp > bestMatch.Timestamp))
            {
                bestMatch = activity;
            }
        }

        if (bestMatch is null)
        {
            return thread.SummaryPreview;
        }

        var singleLine = string.Join(" ", bestMatch.Body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return $"{bestMatch.Actor.DisplayName}: {singleLine}";
    }

    private static bool MatchesActivity(ActivityEvent activity, string query) =>
        activity.Actor.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        activity.Headline.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        activity.Body.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        activity.Source.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
}
