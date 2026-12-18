using Inbox.Models;

namespace Inbox.Services;

public readonly record struct FeedProgress(bool HasLoadedAllPages, bool HasEarlier, DateOnly? IndexedFrom)
{
    public bool CoversRange => HasLoadedAllPages && !HasEarlier;
}

public sealed record InboxSnapshot(
    IReadOnlyList<NotificationThread> Threads,
    bool IsRefreshing,
    TimeSpan PollInterval,
    string? RefreshError = null,
    int PendingMoves = 0,
    int PendingDetails = 0,
    long ConversationRevision = 0,
    FeedProgress Active = default,
    FeedProgress Done = default)
{
    public static InboxSnapshot Empty { get; } = new([], false, TimeSpan.FromMinutes(1));
    public FeedProgress Progress(InboxSection section) => section == InboxSection.Done ? Done : Active;
}

public interface INotificationService
{
    InboxSnapshot Snapshot { get; }
    event Action? Changed;

    Task RefreshAsync(bool incremental, CancellationToken cancellationToken, NotificationRange range = default);
    Task LoadEarlierAsync(InboxSection section, bool allRemaining, CancellationToken cancellationToken);
    Task EnsureDetailsAsync(IReadOnlyList<NotificationThread> threads, CancellationToken cancellationToken);
    /// <returns>The number moved, excluding stale selections and newly updated threads.</returns>
    Task<int> MoveAsync(IReadOnlyList<NotificationThread> threads, InboxSection destination,
        CancellationToken cancellationToken);
    TimelinePage? GetCachedConversation(NotificationThread thread);
    Task<TimelinePage> GetTimelineAsync(NotificationThread thread, string? before,
        CancellationToken cancellationToken);
}
