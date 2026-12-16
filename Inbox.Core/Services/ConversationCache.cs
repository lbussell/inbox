using Inbox.Models;

namespace Inbox.Services;

/// <summary>
/// Recent pages for one authenticated session. The service guards the map with
/// its snapshot lock and starts each lazy request outside that lock.
/// </summary>
internal sealed class ConversationCache : IDisposable
{
    private const int MaxPages = 32;
    private readonly record struct Key(string ThreadId, string Subject, DateTimeOffset Updated, string? Before);
    private sealed class Entry(Lazy<Task<TimelinePage>> request)
    {
        public Lazy<Task<TimelinePage>> Request { get; } = request;
        public long LastUse { get; set; }
    }

    private readonly Dictionary<Key, Entry> _pages = [];
    private readonly CancellationTokenSource _lifetime = new();
    private long _sequence;

    public Lazy<Task<TimelinePage>> GetOrAdd(NotificationThread thread, string? before,
        Func<CancellationToken, Task<TimelinePage>> load)
    {
        var key = new Key(thread.Id, thread.Key, thread.LastActivityAt, before);
        if (!_pages.TryGetValue(key, out var entry) ||
            (entry.Request.IsValueCreated && entry.Request.Value is { IsFaulted: true } or { IsCanceled: true }))
        {
            var token = _lifetime.Token;
            entry = new Entry(new Lazy<Task<TimelinePage>>(() => load(token)));
            _pages[key] = entry;
        }

        entry.LastUse = ++_sequence;
        if (_pages.Count > MaxPages)
            _pages.Remove(_pages.MinBy(pair => pair.Value.LastUse).Key);
        return entry.Request;
    }

    // Reassemble the pages the reader had already opened, stopping at the
    // first gap. A revisit can render this synchronously on its first frame.
    public TimelinePage? Read(NotificationThread thread)
    {
        var page = Completed(null);
        if (page?.EarlierCursor == null) return page;
        var cursor = page.EarlierCursor;
        List<ActivityEvent>? events = null;
        var seen = new HashSet<string>();
        while (cursor != null && seen.Add(cursor) && Completed(cursor) is { } earlier)
        {
            (events ??= [.. page.Events]).AddRange(earlier.Events);
            cursor = earlier.EarlierCursor;
        }
        return events == null ? page : new TimelinePage(events.DistinctBy(e => e.Id).ToArray(), cursor);

        TimelinePage? Completed(string? before)
        {
            var key = new Key(thread.Id, thread.Key, thread.LastActivityAt, before);
            if (!_pages.TryGetValue(key, out var entry) || !entry.Request.IsValueCreated ||
                !entry.Request.Value.IsCompletedSuccessfully) return null;
            entry.LastUse = ++_sequence;
            return entry.Request.Value.Result;
        }
    }

    public void Dispose()
    {
        _pages.Clear();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
