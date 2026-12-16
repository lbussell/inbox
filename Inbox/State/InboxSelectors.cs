using Inbox.Models;

namespace Inbox.State;

internal static class InboxSelectors
{
    public static NotificationThread? Select(
        IReadOnlyList<NotificationThread> visible, string? requestedId) =>
        visible.FirstOrDefault(t => t.Id == requestedId) ?? visible.FirstOrDefault();

    public static string? AfterRemoval(IReadOnlyList<NotificationThread> visible, string removedId)
    {
        if (visible.Count < 2) return null;
        for (var i = 0; i < visible.Count; i++)
        {
            if (visible[i].Id == removedId)
                return visible[i + 1 < visible.Count ? i + 1 : i - 1].Id;
        }
        return null;
    }
}
