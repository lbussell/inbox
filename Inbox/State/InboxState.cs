using Inbox.Models;
using Inbox.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hooks;
using Windows.UI.ViewManagement;

namespace Inbox.State;

internal sealed record InboxUiState(
    InboxSection Section = InboxSection.Inbox,
    string? SelectedThreadId = null,
    bool NarrowShowDetail = false,
    bool NarrowSearchOpen = false);

internal sealed record InboxActions(
    Action<string> SelectThread,
    Action<InboxSection> SetSection,
    Action<ThreadFilters> SetFilters,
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
        INotificationService service)
    {
        var lifetime = UseMemo(() => new CancellationTokenSource(), service);
        var (snapshot, setSnapshot) = UseState(service.Snapshot, threadSafe: true);
        var queue = DispatcherQueue.GetForCurrentThread();

        async Task Load(bool incremental)
        {
            try
            {
                await service.RefreshAsync(incremental, lifetime.Token);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }

        UseEffect(() =>
        {
            void OnChanged() => setSnapshot(service.Snapshot);
            service.Changed += OnChanged;
            _ = Load(incremental: false);
            return () =>
            {
                service.Changed -= OnChanged;
                lifetime.Cancel();
                lifetime.Dispose();
            };
        }, service);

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
        }, snapshot.IsRefreshing, snapshot.PollInterval);

        return (snapshot, UseStableCallback(() => _ = Load(incremental: false)), lifetime.Token);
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
