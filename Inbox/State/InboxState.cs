using Inbox.Models;
using Inbox.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hooks;
using Windows.UI.ViewManagement;

namespace Inbox.State;

internal sealed record InboxUiState(
    InboxSection Section = InboxSection.Inbox,
    NotificationRange Range = default,
    string? SelectedThreadId = null,
    bool NarrowShowDetail = false,
    bool NarrowSearchOpen = false);

internal sealed record InboxActions(
    Action<string> SelectThread,
    Action<InboxSection> SetSection,
    Action<ThreadFilters> SetFilters,
    Action<NotificationRange> SetRange,
    Action<bool> SetRepositoryPickerOpen,
    Action LoadEarlier,
    Func<IReadOnlyList<NotificationThread>, CancellationToken, Task> LoadDetails,
    Action<NotificationThread, InboxSection> Move,
    Action MoveAllToDone,
    Action CancelMoves,
    Action<ActivitySortOrder> SetSortOrder,
    Action<string?> ReportError);

internal abstract class InboxComponent : Component
{
    private static readonly UISettings s_uiSettings = new();

    protected Action UseStableCallback(Action fn)
    {
        var latest = UseRef(fn);
        latest.Current = fn;
        return UseMemo<Action>(() => () => latest.Current());
    }

    protected Action<T> UseStableCallback<T>(Action<T> fn)
    {
        var latest = UseRef(fn);
        latest.Current = fn;
        return UseMemo<Action<T>>(() => arg => latest.Current(arg));
    }

    protected Action<T1, T2> UseStableCallback<T1, T2>(Action<T1, T2> fn)
    {
        var latest = UseRef(fn);
        latest.Current = fn;
        return UseMemo<Action<T1, T2>>(() => (a, b) => latest.Current(a, b));
    }

    protected (InboxSnapshot Snapshot, Action Refresh, CancellationToken Lifetime) UseInboxData(
        INotificationService service, InboxSection section, NotificationRange selection, DateOnly today)
    {
        var index = UseRef(selection);
        var range = InboxSelectors.IndexFor(index.Current, selection, today, service.Snapshot.Progress(section).IndexedFrom);
        index.Current = range;
        var lifetime = UseMemo(() => new CancellationTokenSource(), service, range);
        var token = lifetime.Token;
        var (state, publish) = UseState((Range: range, Snapshot: service.Snapshot));
        var snapshot = state.Range == range ? state.Snapshot : InboxSnapshot.Empty;
        var queue = DispatcherQueue.GetForCurrentThread();

        async Task Load(bool incremental)
        {
            try
            {
                await service.RefreshAsync(incremental, token, range);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        UseEffect(() =>
        {
            // REST, sidebar batches, and conversations finish on different
            // threads. Read the newest snapshot on the UI queue once per burst.
            // A callback queued for a previous date range must never undo it.
            var queued = 0;
            void OnChanged()
            {
                if (Interlocked.Exchange(ref queued, 1) != 0) return;
                queue.TryEnqueue(() =>
                {
                    Interlocked.Exchange(ref queued, 0);
                    if (!token.IsCancellationRequested) publish((range, service.Snapshot));
                });
            }
            service.Changed += OnChanged;
            _ = Load(incremental: false);
            return () =>
            {
                service.Changed -= OnChanged;
                lifetime.Cancel();
                lifetime.Dispose();
            };
        }, service, range);

        // Restart the timer on completion so polls never overlap a long initial sync.
        UseEffect(() =>
        {
            if (snapshot.IsRefreshing)
                return () => { };

            var timer = queue.CreateTimer();
            timer.Interval = snapshot.PollInterval;
            timer.IsRepeating = true;
            timer.Tick += (_, _) => _ = Load(incremental: true);
            timer.Start();
            return () => timer.Stop();
        }, snapshot.IsRefreshing, snapshot.PollInterval, range);

        var threads = UseMemo(() => selection == range ? snapshot.Threads :
            InboxSelectors.WithinDates(snapshot.Threads, selection, today), selection, range, snapshot.Threads, today);
        var view = snapshot;
        if (selection != range)
        {
            var covered = snapshot.Progress(section) with { HasEarlier = false, HasLoadedAllPages = true };
            view = section == InboxSection.Done ? snapshot with { Threads = threads, Done = covered }
                : snapshot with { Threads = threads, Active = covered };
        }
        return (view, UseStableCallback(() => _ = Load(incremental: false)), token);
    }

    // Full-range operations need every title. Stop paging when the user
    // clears the search, leaves Read or closes the repository picker.
    protected void UseFullIndex(INotificationService service, InboxSnapshot snapshot, InboxSection section, bool requested,
        CancellationToken lifetime)
    {
        var source = UseMemo(() => requested ? CancellationTokenSource.CreateLinkedTokenSource(lifetime) : null,
            requested, section, lifetime);
        UseEffect(() => () =>
        {
            source?.Cancel();
            source?.Dispose();
        }, source);
        var ready = snapshot.Progress(section).HasEarlier && !snapshot.IsRefreshing && snapshot.RefreshError == null;
        UseEffect(() =>
        {
            if (ready && source != null) _ = Complete(source.Token);
            return () => { };

            async Task Complete(CancellationToken token)
            {
                try { await service.LoadEarlierAsync(section, true, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }
        }, ready, source, service);
    }

    protected DateGroup UseFilterDetails(INotificationService service, InboxSnapshot snapshot, InboxSection section,
        ThreadFilters filters, CancellationToken lifetime, NotificationRange range, DateOnly today, DayOfWeek firstDayOfWeek)
    {
        // Derive the wait from the actual candidates. This also disables a
        // filtered bulk action during the debounce, before the first request.
        var candidates = UseMemo(() => filters.DetailCandidates(snapshot.Threads, section),
            filters, section, snapshot.Threads);
        var pending = UseMemo(() => ThreadGroup.AwaitingDetails(candidates, today, firstDayOfWeek, TimeZoneInfo.Local),
            candidates, today, firstDayOfWeek);
        var complete = snapshot.Progress(section).CoversRange;
        var waiting = complete && pending != DateGroup.None;
        UseEffect(() =>
        {
            if (!waiting || snapshot.IsRefreshing)
                return () => { };

            var source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var token = source.Token;
            _ = Resolve();
            return () =>
            {
                source.Cancel();
                source.Dispose();
            };

            async Task Resolve()
            {
                try
                {
                    // A typed author or state filter is the only reason to
                    // resolve offscreen metadata. Restrict it to possible hits.
                    await Task.Delay(250, token);
                    await service.EnsureDetailsAsync(candidates, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }
        }, filters, section, range, waiting, snapshot.IsRefreshing, lifetime);
        // A failed index has no more pages coming until retry.
        return !complete && snapshot.RefreshError != null ? DateGroup.None : pending;
    }

    protected (T Value, Action<T> SetValue) UseSetting<T>(ISettingsStore store, string key, T fallback)
    {
        var initial = UseMemo(() => store.Load(key, fallback), store, key);
        var (value, setValue) = UseState(initial);
        var update = UseMemo<Action<T>>(() => next =>
        {
            store.Save(key, next);
            setValue(next);
        }, store, key);
        return (value, update);
    }

    protected DateTimeOffset UseMinuteClock()
    {
        var (now, setNow) = UseState(DateTimeOffset.Now);
        UseEffect(() =>
        {
            var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(60);
            timer.IsRepeating = true;
            timer.Tick += (_, _) => setNow(DateTimeOffset.Now);
            timer.Start();
            return () => timer.Stop();
        }, Array.Empty<object>());
        return now;
    }

    protected double UseTextScaleFactor()
    {
        var (scale, setScale) = UseState(s_uiSettings.TextScaleFactor, threadSafe: true);
        UseEffect(() =>
        {
            void OnChanged(UISettings sender, object _) => setScale(sender.TextScaleFactor);
            s_uiSettings.TextScaleFactorChanged += OnChanged;
            return () => s_uiSettings.TextScaleFactorChanged -= OnChanged;
        }, Array.Empty<object>());
        return scale;
    }
}
