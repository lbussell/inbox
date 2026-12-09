using Inbox.Models;

namespace Inbox.State;

/// <summary>
/// Pure selection and layout helpers derived from visible threads and window dimensions.
/// </summary>
internal static class InboxSelectors
{
    public static string? ResolveSelectedId(
        IReadOnlyList<NotificationThread> visibleThreads,
        string? requestedId)
    {
        if (visibleThreads.Count == 0)
        {
            return null;
        }

        if (requestedId is not null)
        {
            foreach (var thread in visibleThreads)
            {
                if (thread.Id == requestedId)
                {
                    return requestedId;
                }
            }
        }

        return visibleThreads[0].Id;
    }

    public static string? FindNextSelectionAfterRemoval(
        IReadOnlyList<NotificationThread> visibleThreads,
        string removedId,
        string? currentSelectedId)
    {
        if (removedId != currentSelectedId || visibleThreads.Count <= 1)
        {
            return null;
        }

        for (var i = 0; i < visibleThreads.Count; i++)
        {
            if (visibleThreads[i].Id == removedId)
            {
                return i + 1 < visibleThreads.Count
                    ? visibleThreads[i + 1].Id
                    : visibleThreads[i - 1].Id;
            }
        }

        return null;
    }

    public static bool ShouldUseSourceDropdown(
        NotificationThread? selectedThread,
        double detailAvailableWidth,
        bool isNarrowLayout,
        double textScaleFactor)
    {
        if (selectedThread is null || selectedThread.Sources.Length <= 1)
        {
            return false;
        }

        var hPad = isNarrowLayout ? 16.0 : 24.0;
        var barWidth = Math.Max(240.0, detailAvailableWidth - hPad * 2);
        var estimatedTabsWidth = (80 + selectedThread.Sources.Length * 116) * textScaleFactor;
        var estimatedSortWidth = 148 * textScaleFactor;
        return barWidth < estimatedTabsWidth + estimatedSortWidth;
    }
}
