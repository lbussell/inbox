using Inbox.Models;

namespace Inbox.Services;

/// <summary>
/// Abstraction for retrieving and mutating unified, deduplicated notification threads.
/// Swap the DI registration in <see cref="ServiceRegistration"/> to replace the mock
/// data source with real provider integrations.
/// </summary>
public interface INotificationService
{
    event Action? ThreadsChanged;

    Task<IReadOnlyList<NotificationThread>> GetThreadsAsync(CancellationToken cancellationToken = default);

    Task SetArchivedAsync(string threadId, bool isArchived, CancellationToken cancellationToken = default);

    Task SetMutedAsync(string threadId, bool isMuted, CancellationToken cancellationToken = default);
}
