using Inbox.Models;
using Octokit;
using Octokit.Internal;

namespace Inbox.Services;

/// <summary>
/// Owns the signed-in account's snapshot. A full sync reconciles removals. Polls
/// request only changes, with an overlap for activity arriving during pagination.
/// </summary>
public sealed class GitHubNotificationService : INotificationService, IDisposable
{
    private readonly Func<CancellationToken, Task<string>> _getToken;
    private readonly HttpClientAdapter _http;
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _writes = new(1);
    private readonly SemaphoreSlim _lookups = new(1);
    private readonly SemaphoreSlim _recentLookups = new(1);
    private readonly Dictionary<string, NotificationThread> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _changedDuringRefresh = new(StringComparer.OrdinalIgnoreCase);
    private GitHubApi? _api;
    private DateTimeOffset? _lastRefresh;
    private volatile InboxSnapshot _snapshot = InboxSnapshot.Empty;

    public GitHubNotificationService() : this(GitHubCli.GetTokenAsync, () => new VersionHandler()) { }

    internal GitHubNotificationService(Func<CancellationToken, Task<string>> getToken, Func<HttpMessageHandler> handler)
    {
        _getToken = getToken;
        _http = new HttpClientAdapter(handler);
    }

    public InboxSnapshot Snapshot => _snapshot;
    public event Action? Changed;

    public async Task RefreshAsync(bool incremental, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_snapshot.IsRefreshing || (!incremental && _snapshot.PendingMoves > 0)) return;
            _changedDuringRefresh.Clear();
            _snapshot = _snapshot with { IsRefreshing = true, RefreshError = null };
        }
        Changed?.Invoke();

        var lookups = new List<Task>();
        var authenticated = false;
        try
        {
            var token = await _getToken(cancellationToken).ConfigureAwait(false);
            authenticated = true;
            if (_api?.UsesToken(token) != true)
            {
                ResetAccount(new GitHubApi(token, _http));
                Changed?.Invoke();
            }

            var since = incremental ? _lastRefresh?.AddMinutes(-1) : null;
            var started = DateTimeOffset.UtcNow;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pollInterval = TimeSpan.FromMinutes(1);
            // Alternate feeds so a long Inbox doesn't hold up the first Done page.
            var feeds = new Queue<(bool Done, int Page)>([(false, 1), (true, 1)]);
            while (feeds.TryDequeue(out var feed))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = await _api!.GetPageAsync(feed.Done, feed.Page, since, cancellationToken).ConfigureAwait(false);
                if (page.PollInterval > pollInterval) pollInterval = page.PollInterval;
                if (page.HasNextPage) feeds.Enqueue((feed.Done, feed.Page + 1));

                var pending = MergePage(_api, page.Threads, seen, refreshStates: !incremental && feed.Page == 1);
                if (pending.Count > 0)
                    lookups.Add(ResolveDetailsAsync(_api, pending, cancellationToken, priority: incremental));
            }

            lock (_gate)
            {
                if (since == null)
                {
                    foreach (var key in _items.Keys.Where(k => !seen.Contains(k) && !_changedDuringRefresh.Contains(k)).ToArray())
                        _items.Remove(key);
                    PublishItems();
                }
                _lastRefresh = started;
                _snapshot = _snapshot with
                {
                    HasLoadedAllPages = true,
                    PollInterval = pollInterval,
                };
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            if (!authenticated || error is AuthorizationException) ResetAccount(null);
            lock (_gate)
                _snapshot = _snapshot with { RefreshError = GitHubApi.Translate(error).Message };
        }
        finally
        {
            lock (_gate)
                _snapshot = _snapshot with { IsRefreshing = false };
            Changed?.Invoke();
            // Membership is authoritative now. Polling and triage can continue
            // while the slower, serialized GraphQL lookups finish in the background.
            await Task.WhenAll(lookups).ConfigureAwait(false);
        }
    }

    private void ResetAccount(GitHubApi? api)
    {
        lock (_gate)
        {
            _api = api;
            _items.Clear();
            _lastRefresh = null;
            _snapshot = InboxSnapshot.Empty with { IsRefreshing = true, PendingMoves = _snapshot.PendingMoves };
        }
    }

    private sealed record Lookup(NotificationThread Thread, NotificationThread? Previous);

    private List<Lookup> MergePage(GitHubApi api, IReadOnlyList<NotificationThread> threads,
        HashSet<string> seen, bool refreshStates = false)
    {
        var pending = new List<Lookup>();
        var changed = false;
        lock (_gate)
        {
            if (api != _api) return pending;
            foreach (var thread in threads)
            {
                _items.TryGetValue(thread.Key, out var prior);
                var duplicate = !seen.Add(thread.Key);
                var sameVersion = prior?.LastActivityAt == thread.LastActivityAt;
                if (prior?.LastActivityAt > thread.LastActivityAt ||
                    (sameVersion && (duplicate || _changedDuringRefresh.Contains(thread.Key))))
                    continue;

                var resurfaced = thread.Section == InboxSection.Inbox && prior is { Section: not InboxSection.Inbox };
                // GitHub can omit last_read_at on a completed notification. Keep
                // the known boundary through repeated refreshes of the same item.
                var lastRead = thread.LastReadAt;
                if (prior?.LastReadAt is { } known && (lastRead == null || lastRead < known))
                    lastRead = known;
                if (resurfaced && (lastRead == null || lastRead < prior!.LastActivityAt))
                    lastRead = prior!.LastActivityAt;
                var next = (thread with
                {
                    Details = prior?.Details,
                    LastReadAt = lastRead,
                }).WithActivitySince(prior);
                if (!sameVersion || resurfaced || refreshStates || (next.Details == null && _snapshot.PendingDetails == 0))
                    pending.Add(new Lookup(next, prior));
                if (next == prior) continue;
                _items[thread.Key] = next;
                changed = true;
            }
            _snapshot = _snapshot with { PendingDetails = _snapshot.PendingDetails + pending.Count };
            if (changed) PublishItems();
        }
        if (changed || pending.Count > 0) Changed?.Invoke();
        return pending;
    }

    private async Task ResolveDetailsAsync(GitHubApi api, List<Lookup> pending, CancellationToken ct, bool priority)
    {
        // A poll with fresh activity should not queue behind an account's entire backfill.
        var gate = priority ? _recentLookups : _lookups;
        try
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (api != _api) return;
                var subjects = await api.GetSubjectsAsync(pending.Select(p => p.Thread).ToArray(), ct).ConfigureAwait(false);
                lock (_gate)
                {
                    if (api != _api) return;
                    foreach (var (thread, prior) in pending)
                    {
                        // A lookup may finish after this thread was moved or received new activity.
                        if (subjects.TryGetValue(thread.Id, out var details) &&
                            _items.TryGetValue(thread.Key, out var current) &&
                            current.Id == thread.Id && current.LastActivityAt == thread.LastActivityAt)
                            _items[thread.Key] = (current with { Details = details }).WithActivitySince(prior);
                    }
                    PublishItems();
                }
            }
            finally { gate.Release(); }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (api == _api)
                    _snapshot = _snapshot with { RefreshError = GitHubApi.Translate(e).Message };
            }
        }
        finally
        {
            lock (_gate)
            {
                if (api == _api)
                    _snapshot = _snapshot with { PendingDetails = _snapshot.PendingDetails - pending.Count };
            }
            Changed?.Invoke();
        }
    }

    public async Task<int> MoveAsync(IReadOnlyList<NotificationThread> threads, InboxSection destination,
        CancellationToken cancellationToken)
    {
        GitHubApi account;
        lock (_gate)
        {
            account = _api ?? throw new InvalidOperationException("Sign in to GitHub and refresh the inbox.");
            _snapshot = _snapshot with { PendingMoves = _snapshot.PendingMoves + threads.Count };
        }
        Changed?.Invoke();
        var remaining = threads.Count;
        var moved = 0;
        try
        {
            foreach (var requested in threads)
            {
                await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (!CanMove(requested)) continue;

                    // A batch can run for minutes. Do not dismiss a comment that
                    // arrived on GitHub while its row was waiting in the queue.
                    if (requested.Section == InboxSection.Read)
                    {
                        var latest = await account.GetThreadAsync(requested.Id, cancellationToken).ConfigureAwait(false);
                        if (latest == null || latest.Id != requested.Id ||
                            !latest.Key.Equals(requested.Key, StringComparison.OrdinalIgnoreCase)) continue;
                        if (latest.Section != InboxSection.Read || latest.LastActivityAt != requested.LastActivityAt)
                        {
                            var pending = MergePage(account, [latest], []);
                            if (pending.Count > 0)
                                await ResolveDetailsAsync(account, pending, cancellationToken, priority: true).ConfigureAwait(false);
                            continue;
                        }
                        // The account or local version can change during the remote check.
                        if (!CanMove(requested)) continue;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    await account.MoveAsync(requested.Id, destination).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (account == _api && _items.TryGetValue(requested.Key, out var current) &&
                            current.Id == requested.Id && current.LastActivityAt == requested.LastActivityAt)
                        {
                            _items[requested.Key] = current with
                            {
                                Section = destination, LastReadAt = current.LastActivityAt, NewActivity = null,
                            };
                            if (_snapshot.IsRefreshing) _changedDuringRefresh.Add(requested.Key);
                            moved++;
                            PublishItems();
                        }
                    }
                }
                finally
                {
                    _writes.Release();
                    remaining--;
                    FinishMoves(1);
                }

                // GitHub recommends spacing batches of mutating requests by at least one second.
                if (remaining > 0)
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            throw GitHubApi.Translate(error);
        }
        finally
        {
            if (remaining > 0) FinishMoves(remaining);
        }
        return moved;

        bool CanMove(NotificationThread requested)
        {
            lock (_gate)
            {
                if (account != _api)
                    throw new InvalidOperationException("Your GitHub account changed. Refresh and try again.");
                return _items.TryGetValue(requested.Key, out var current) &&
                    current.Id == requested.Id && current.LastActivityAt == requested.LastActivityAt &&
                    current.Section == requested.Section && current.Section != InboxSection.Done &&
                    current.Section != destination;
            }
        }
    }

    public async Task<TimelinePage> GetTimelineAsync(NotificationThread thread, string? before,
        CancellationToken cancellationToken)
    {
        GitHubApi api;
        lock (_gate)
        {
            if (_api == null || !_items.TryGetValue(thread.Key, out var current) || current.Id != thread.Id)
                throw new InvalidOperationException("Refresh to load this conversation.");
            api = _api;
        }

        try
        {
            // A filtered or scrolled-to item can be far back in the queue. Give
            // it the state returned with its conversation without another request.
            var (page, details) = await api.GetTimelineAsync(thread, before, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var changed = false;
            lock (_gate)
            {
                if (_api != api)
                    throw new InvalidOperationException("Your GitHub account changed. Refresh and try again.");
                if (details != null && _items.TryGetValue(thread.Key, out var current) &&
                    current.Id == thread.Id && current.LastActivityAt == thread.LastActivityAt &&
                    current.Details != details)
                {
                    _items[thread.Key] = (current with { Details = details }).WithActivitySince(current);
                    PublishItems();
                    changed = true;
                }
            }
            if (changed) Changed?.Invoke();
            return page;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            throw GitHubApi.Translate(error);
        }
    }

    private void PublishItems() => _snapshot = _snapshot with { Threads = _items.Values.ToArray() };

    private void FinishMoves(int count)
    {
        lock (_gate)
            _snapshot = _snapshot with { PendingMoves = _snapshot.PendingMoves - count };
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _http.Dispose();
        _writes.Dispose();
        _lookups.Dispose();
        _recentLookups.Dispose();
    }

    internal sealed class VersionHandler() : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
            return base.SendAsync(request, cancellationToken);
        }
    }
}
