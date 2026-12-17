using Inbox.Models;

namespace Inbox.Services;

public sealed record InboxSnapshot(
    IReadOnlyList<NotificationThread> Threads,
    bool IsRefreshing,
    bool HasLoadedAllPages,
    TimeSpan PollInterval,
    string? RefreshError = null,
    int PendingMoves = 0,
    int PendingDetails = 0,
    bool HasEarlier = false,
    long ConversationRevision = 0,
    DateOnly? IndexedFrom = null)
{
    public static InboxSnapshot Empty { get; } = new([], false, false, TimeSpan.FromMinutes(1));
    public bool CoversRange => HasLoadedAllPages && !HasEarlier;
}

public interface INotificationService
{
    InboxSnapshot Snapshot { get; }
    event Action? Changed;

    Task RefreshAsync(bool incremental, CancellationToken cancellationToken, NotificationRange range = default);
    Task LoadEarlierAsync(bool allRemaining, CancellationToken cancellationToken);
    Task EnsureDetailsAsync(IReadOnlyList<NotificationThread> threads, CancellationToken cancellationToken);
    /// <returns>The number moved, excluding stale selections and newly updated threads.</returns>
    Task<int> MoveAsync(IReadOnlyList<NotificationThread> threads, InboxSection destination,
        CancellationToken cancellationToken);
    TimelinePage? GetCachedConversation(NotificationThread thread);
    Task<TimelinePage> GetTimelineAsync(NotificationThread thread, string? before,
        CancellationToken cancellationToken);
}
