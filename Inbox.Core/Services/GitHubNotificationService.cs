using System.Globalization;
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
    private ConversationCache _conversations = new();
    private readonly TimeProvider _clock;
    private readonly Dictionary<(string Id, DateTimeOffset Updated), TaskCompletionSource> _inFlight = [];
    private NotificationRange _range;
    private NotificationBounds _bounds;
    private DateTimeOffset? _loadedStart;
    private long _refreshId;
    private DateTimeOffset? _lastRefresh;
    private volatile InboxSnapshot _snapshot = InboxSnapshot.Empty;

    public GitHubNotificationService() : this(GitHubCli.GetTokenAsync, () => new VersionHandler()) { }

    internal GitHubNotificationService(Func<CancellationToken, Task<string>> getToken, Func<HttpMessageHandler> handler,
        TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _getToken = getToken;
        _http = new HttpClientAdapter(handler);
    }

    public InboxSnapshot Snapshot => _snapshot;
    public event Action? Changed;

    public Task RefreshAsync(bool incremental, CancellationToken cancellationToken, NotificationRange range = default) =>
        SyncAsync(incremental ? SyncMode.Poll : SyncMode.Refresh, range, cancellationToken);

    public Task LoadEarlierAsync(bool allRemaining, CancellationToken cancellationToken) =>
        SyncAsync(allRemaining ? SyncMode.AllEarlier : SyncMode.NextGroup, null, cancellationToken);

    private enum SyncMode { Refresh, Poll, NextGroup, AllEarlier }

    private async Task SyncAsync(SyncMode mode, NotificationRange? requested, CancellationToken cancellationToken)
    {
        var incremental = mode == SyncMode.Poll;
        var older = mode is SyncMode.NextGroup or SyncMode.AllEarlier;
        NotificationBounds bounds;
        long refresh;
        lock (_gate)
        {
            if (older && !_snapshot.HasEarlier) return;
            var range = requested ?? _range;
            bounds = range.Resolve(_clock);
            var switching = _range != range || _bounds != bounds;
            if (!switching && (_snapshot.IsRefreshing || (mode == SyncMode.Refresh && _snapshot.PendingMoves > 0))) return;
            if (switching)
            {
                _range = range;
                _bounds = bounds;
                ResetAccount(null);
            }
            refresh = ++_refreshId;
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
            var started = _clock.GetUtcNow();
            GitHubApi api;
            bool reconcile;
            lock (_gate)
            {
                if (refresh != _refreshId) return;
                if (_api?.UsesToken(token) != true)
                    ResetAccount(new GitHubApi(token, _http));
                api = _api!;
                var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
                if (_loadedStart == null)
                {
                    older = false;
                    bounds = bounds.LatestGroup(_clock, firstDay);
                }
                else if (older)
                {
                    bounds = bounds with { End = _loadedStart.Value };
                    if (mode == SyncMode.NextGroup) bounds = bounds.LatestGroup(_clock, firstDay);
                }
                else
                {
                    bounds = bounds with { Start = _loadedStart.Value };
                }
                reconcile = !incremental || _lastRefresh == null;
                if (!reconcile && _lastRefresh is { } last)
                {
                    // Keep checking the CLI identity, but don't repeatedly
                    // download a historical range that has already been loaded.
                    if (last >= bounds.End) return;
                    var overlap = last.AddMinutes(-1);
                    if (overlap > bounds.Start) bounds = bounds with { Start = overlap };
                }
            }
            Changed?.Invoke();

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pollInterval = TimeSpan.FromMinutes(1);
            // Only index titles in the requested interval. Keep interleaving
            // the two feeds so Done is accessible while the main list fills.
            var feeds = new Queue<(bool Done, int Page)>([(false, 1), (true, 1)]);
            while (feeds.TryDequeue(out var feed))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = await api.GetPageAsync(feed.Done, feed.Page, bounds, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (refresh != Volatile.Read(ref _refreshId)) return;
                if (page.PollInterval > pollInterval) pollInterval = page.PollInterval;
                if (page.HasNextPage) feeds.Enqueue((feed.Done, feed.Page + 1));

                var pending = MergePage(api, page.Threads, seen, retryUnavailable: mode == SyncMode.Refresh,
                    warmFirstRows: reconcile && !older && !feed.Done && feed.Page == 1);
                if (pending.Count > 0)
                    lookups.Add(ResolveDetailsAsync(api, pending, cancellationToken, priority: incremental));
            }

            lock (_gate)
            {
                if (refresh != _refreshId) return;
                if (reconcile)
                {
                    foreach (var key in _items.Keys.Where(k => bounds.Contains(_items[k].LastActivityAt) &&
                        !seen.Contains(k) && !_changedDuringRefresh.Contains(k)).ToArray())
                        _items.Remove(key);
                    _loadedStart = bounds.Start;
                    PublishItems();
                }
                if (!older) _lastRefresh = started;
                // An explicit refresh can pick up edits that did not generate a notification.
                if (mode == SyncMode.Refresh && _snapshot.HasLoadedAllPages)
                {
                    ResetConversations();
                    _snapshot = _snapshot with { ConversationRevision = _snapshot.ConversationRevision + 1 };
                }
                _snapshot = _snapshot with
                {
                    HasLoadedAllPages = true,
                    HasEarlier = _loadedStart > _bounds.Start,
                    IndexedFrom = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(_loadedStart!.Value, _clock.LocalTimeZone).DateTime),
                    PollInterval = pollInterval,
                };
            }
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (refresh != _refreshId) return;
                if (!authenticated || error is AuthorizationException) ResetAccount(null);
                _snapshot = _snapshot with { RefreshError = GitHubApi.Translate(error).Message };
            }
        }
        finally
        {
            lock (_gate)
            {
                if (refresh == _refreshId)
                    _snapshot = _snapshot with { IsRefreshing = false };
            }
            Changed?.Invoke();
            await Task.WhenAll(lookups).ConfigureAwait(false);
        }
    }

    // Called only under _gate. Changing the period also invalidates the old
    // API identity, so late results cannot populate a different range.
    private void ResetAccount(GitHubApi? api)
    {
        var revision = _snapshot.ConversationRevision + (_api == null ? 0 : 1);
        ResetConversations();
        _api = api;
        _items.Clear();
        foreach (var waiter in _inFlight.Values) waiter.TrySetResult();
        _inFlight.Clear();
        _loadedStart = null;
        _lastRefresh = null;
        _snapshot = InboxSnapshot.Empty with
        {
            IsRefreshing = true, PendingMoves = _snapshot.PendingMoves, ConversationRevision = revision,
        };
    }

    private void ResetConversations()
    {
        var previous = _conversations;
        _conversations = new ConversationCache();
        previous.Dispose();
    }

    private sealed record Lookup(NotificationThread Thread, NotificationThread? Previous);

    public async Task EnsureDetailsAsync(IReadOnlyList<NotificationThread> threads, CancellationToken cancellationToken)
    {
        GitHubApi? api;
        lock (_gate) api = _api;
        if (api == null || threads.Count == 0) return;
        // Claim one batch at a time. A month-wide author search must never
        // reserve the entire queue ahead of rows the user just scrolled to.
        foreach (var batch in threads.Where(t => t.NeedsDetails).Chunk(50))
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pending = new List<Lookup>();
                var shared = new HashSet<Task>();
                lock (_gate)
                {
                    if (api != _api) return;
                    foreach (var thread in batch)
                    {
                        if (!_items.TryGetValue(thread.Key, out var current) || current.Id != thread.Id ||
                            current.LastActivityAt != thread.LastActivityAt || !current.NeedsDetails) continue;
                        var version = (thread.Id, thread.LastActivityAt);
                        if (_inFlight.TryGetValue(version, out var waiter)) shared.Add(waiter.Task);
                        else
                        {
                            _inFlight.Add(version, new(TaskCreationOptions.RunContinuationsAsynchronously));
                            pending.Add(new Lookup(current, null));
                        }
                    }
                    if (pending.Count > 0) _snapshot = _snapshot with { PendingDetails = _inFlight.Count };
                }
                if (pending.Count > 0)
                {
                    Changed?.Invoke();
                    await ResolveDetailsAsync(api, pending, cancellationToken, priority: threads.Count <= 50)
                        .ConfigureAwait(false);
                }
                if (shared.Count == 0) break;
                // A filter can be cancelled while another view still needs its
                // results. Re-check only this batch once those requests settle.
                await Task.WhenAll(shared).WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private List<Lookup> MergePage(GitHubApi api, IReadOnlyList<NotificationThread> threads,
        HashSet<string> seen, bool retryUnavailable = false, bool warmFirstRows = false)
    {
        var pending = new List<Lookup>();
        var changed = false;
        lock (_gate)
        {
            if (api != _api) return pending;
            foreach (var thread in threads)
            {
                _items.TryGetValue(thread.Key, out var prior);
                if (!_bounds.Contains(thread.LastActivityAt))
                {
                    // A recheck before a bulk action can discover activity
                    // that moved a thread out of the historical interval.
                    if (prior != null && prior.LastActivityAt < thread.LastActivityAt)
                        changed |= _items.Remove(thread.Key);
                    continue;
                }
                var duplicate = !seen.Add(thread.Key);
                var sameVersion = prior?.LastActivityAt == thread.LastActivityAt;
                if (prior?.LastActivityAt > thread.LastActivityAt ||
                    (sameVersion && (duplicate || _changedDuringRefresh.Contains(thread.Key))))
                    continue;

                var resurfaced = thread.Section == InboxSection.Inbox && prior is { Section: not InboxSection.Inbox };
                var next = (thread with
                {
                    Details = !sameVersion && prior?.Details is { } old
                        ? old with { Conversation = null, LatestActivity = null } : prior?.Details,
                    DetailsUnavailable = sameVersion && prior!.DetailsUnavailable && !retryUnavailable,
                }).WithActivitySince(prior);
                // Warm at most one viewport. The rest is requested by the
                // virtualized list, a filter, or an actual change to a known item.
                if (((warmFirstRows && pending.Count < 12) || resurfaced || (!sameVersion && prior?.Details != null)) &&
                    _inFlight.TryAdd((next.Id, next.LastActivityAt), new(TaskCreationOptions.RunContinuationsAsynchronously)))
                    pending.Add(new Lookup(next, prior));
                if (next == prior) continue;
                _items[thread.Key] = next;
                changed = true;
            }
            _snapshot = _snapshot with { PendingDetails = _inFlight.Count };
            if (changed) PublishItems();
        }
        if (changed || pending.Count > 0) Changed?.Invoke();
        return pending;
    }

    private async Task ResolveDetailsAsync(GitHubApi api, IReadOnlyList<Lookup> pending, CancellationToken ct, bool priority)
    {
        // Keep viewport and poll requests responsive during a broad filter.
        var gate = priority ? _recentLookups : _lookups;
        IReadOnlyDictionary<string, SubjectDetails>? subjects = null;
        string? error = null;
        try
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (api != _api) return;
                subjects = await api.GetSubjectsAsync(pending.Select(p => p.Thread).ToArray(), ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }
            finally { gate.Release(); }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            error = GitHubApi.Translate(e).Message;
        }
        finally
        {
            lock (_gate)
            {
                if (api == _api)
                {
                    var changed = false;
                    foreach (var (thread, prior) in pending)
                    {
                        if (_inFlight.Remove((thread.Id, thread.LastActivityAt), out var waiter))
                            waiter.TrySetResult();
                        // A lookup may finish after its filter was cleared or its thread changed.
                        if (ct.IsCancellationRequested || !_items.TryGetValue(thread.Key, out var current) ||
                            current.Id != thread.Id || current.LastActivityAt != thread.LastActivityAt) continue;
                        if (subjects != null && subjects.TryGetValue(thread.Id, out var details))
                        {
                            // A conversation fetched after this batch started owns
                            // the title, state and branches, regardless of arrival order.
                            var loaded = current.Details;
                            details = loaded?.Conversation != null &&
                                !ReferenceEquals(loaded.Conversation, thread.Details?.Conversation)
                                ? WithLatestPreview(loaded, details)
                                : details with { Conversation = loaded?.Conversation };
                            _items[thread.Key] = (current with { Details = details, DetailsUnavailable = false })
                                .WithActivitySince(prior);
                        }
                        else if (current.Details == null)
                            _items[thread.Key] = current with { DetailsUnavailable = true };
                        else continue;
                        changed = true;
                    }
                    if (changed) PublishItems();
                    _snapshot = _snapshot with
                    {
                        PendingDetails = _inFlight.Count,
                        RefreshError = error ?? _snapshot.RefreshError,
                    };
                }
            }
            Changed?.Invoke();
        }
    }

    private static SubjectDetails WithLatestPreview(SubjectDetails details, SubjectDetails? other) =>
        other?.LatestActivity is { } latest &&
            (details.LatestActivity == null || latest.Timestamp > details.LatestActivity.Timestamp)
            ? details with { LatestActivity = latest } : details;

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
                    // The conversation can contain activity newer than the last
                    // notification. Acknowledge it through the user's action,
                    // without including events that arrive during the request.
                    var readAt = requested.Section == InboxSection.Inbox
                        ? _clock.GetUtcNow() : requested.LastReadAt ?? requested.LastActivityAt;
                    if (readAt < requested.LastActivityAt) readAt = requested.LastActivityAt;
                    await account.MoveAsync(requested.Id, destination).ConfigureAwait(false);
                    lock (_gate)
                    {
                        if (account == _api && _items.TryGetValue(requested.Key, out var current) &&
                            current.Id == requested.Id && current.LastActivityAt == requested.LastActivityAt)
                        {
                            _items[requested.Key] = current with
                            {
                                Section = destination,
                                LastReadAt = current.LastReadAt > readAt ? current.LastReadAt : readAt,
                                NewActivity = null,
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

    public TimelinePage? GetCachedConversation(NotificationThread thread)
    {
        lock (_gate)
            return IsCurrent(thread) ? _conversations.Read(thread) : null;
    }

    private bool IsCurrent(NotificationThread thread) =>
        _items.TryGetValue(thread.Key, out var current) && current.Id == thread.Id &&
        current.LastActivityAt == thread.LastActivityAt;

    public async Task<TimelinePage> GetTimelineAsync(NotificationThread thread, string? before,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Lazy<Task<TimelinePage>> request;
        lock (_gate)
        {
            if (_api is not { } api || !IsCurrent(thread))
                throw new InvalidOperationException("Refresh to load this conversation.");
            request = _conversations.GetOrAdd(thread, before, ct => LoadTimelineAsync(api, thread, before, ct));
        }
        // Navigating away cancels this view's wait. A quick return can join
        // the same in-flight request, even if it hasn't populated the cache yet.
        return await request.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<TimelinePage> LoadTimelineAsync(GitHubApi api, NotificationThread thread, string? before,
        CancellationToken cancellationToken)
    {
        try
        {
            // A filtered or scrolled-to item can be far back in the queue. Give
            // it the state returned with its conversation without another request.
            var (page, details) = await api.GetTimelineAsync(thread, before, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var changed = false;
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_api != api)
                    throw new InvalidOperationException("Your GitHub account changed. Refresh and try again.");
                if (details != null && _items.TryGetValue(thread.Key, out var current) &&
                    current.Id == thread.Id && current.LastActivityAt == thread.LastActivityAt &&
                    current.Details != details)
                {
                    details = WithLatestPreview(details, current.Details);
                    _items[thread.Key] = (current with { Details = details, DetailsUnavailable = false }).WithActivitySince(current);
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
        lock (_gate) _conversations.Dispose();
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
