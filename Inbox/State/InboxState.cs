using Inbox.Models;
using Inbox.Services;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hooks;
using Windows.UI.ViewManagement;

namespace Inbox.State;

internal sealed record InboxUiState(
    InboxFilter ActiveFilter,
    NotificationSource? ActiveSourceFilter,
    string SearchQuery,
    string? SelectedThreadId,
    bool NarrowShowDetail,
    bool NarrowSearchOpen,
    string? LastArchivedId)
{
    public static readonly InboxUiState Initial = new(
        ActiveFilter: InboxFilter.All,
        ActiveSourceFilter: null,
        SearchQuery: "",
        SelectedThreadId: null,
        NarrowShowDetail: false,
        NarrowSearchOpen: false,
        LastArchivedId: null);
}

internal abstract record InboxAction
{
    public sealed record SelectThread(string ThreadId, bool OpenDetailInNarrow) : InboxAction;
    public sealed record SetSelectedId(string? ThreadId) : InboxAction;
    public sealed record SetFilter(InboxFilter Filter) : InboxAction;
    public sealed record SetSourceFilter(NotificationSource? Source) : InboxAction;
    public sealed record SetSearchQuery(string Query) : InboxAction;
    public sealed record SetNarrowSearchOpen(bool Open) : InboxAction;
    public sealed record CloseNarrowDetail() : InboxAction;
    public sealed record ThreadRemovedFromView(
        string ThreadId,
        string? NextSelectionId,
        bool IsWide,
        bool IsArchiveAction) : InboxAction;
    public sealed record ClearLastArchived(string ThreadId) : InboxAction;
    public sealed record ClearFilters() : InboxAction;
}

internal static class InboxReducer
{
    public static InboxUiState Reduce(InboxUiState state, InboxAction action) => action switch
    {
        InboxAction.SelectThread a => state with
        {
            SelectedThreadId = a.ThreadId,
            NarrowShowDetail = a.OpenDetailInNarrow ? true : state.NarrowShowDetail,
        },
        InboxAction.SetSelectedId a => state with { SelectedThreadId = a.ThreadId },
        InboxAction.SetFilter a => state with { ActiveFilter = a.Filter },
        InboxAction.SetSourceFilter a => state with { ActiveSourceFilter = a.Source },
        InboxAction.SetSearchQuery a => state with { SearchQuery = a.Query },
        InboxAction.SetNarrowSearchOpen a => state with { NarrowSearchOpen = a.Open },
        InboxAction.CloseNarrowDetail => state with { NarrowShowDetail = false },
        InboxAction.ThreadRemovedFromView a => state with
        {
            SelectedThreadId = a.NextSelectionId ?? state.SelectedThreadId,
            LastArchivedId = a.IsArchiveAction
                ? a.ThreadId
                : (state.LastArchivedId == a.ThreadId ? null : state.LastArchivedId),
            NarrowShowDetail = a.IsWide ? state.NarrowShowDetail : false,
        },
        InboxAction.ClearLastArchived a => state.LastArchivedId == a.ThreadId
            ? state with { LastArchivedId = null }
            : state,
        InboxAction.ClearFilters => state with
        {
            ActiveFilter = InboxFilter.All,
            ActiveSourceFilter = null,
            SearchQuery = "",
        },
        _ => state,
    };
}

internal sealed record InboxData(
    IReadOnlyList<NotificationThread> Threads,
    bool IsLoading,
    bool IsReloading,
    string? LoadError,
    string? MutationError,
    Action Reload,
    Action<string, bool, string?> RunArchive,
    Action<string, bool> RunMute,
    Action DismissMutationError);

/// <summary>
/// Stable memoized action bundle passed to list and detail panes so child components
/// can compare props cleanly without recreating callbacks every render.
/// </summary>
internal sealed record InboxActions(
    Action<string> SelectThread,
    Action<InboxFilter> SetFilter,
    Action<NotificationSource?> SetSourceFilter,
    Action ClearFilters,
    Action<string, bool> ToggleMute,
    Action<string, bool> ToggleArchive,
    Action<ActivitySortOrder> SetSortOrder);

/// <summary>
/// Base component providing reusable hooks for persistent settings, data/mutations, stable callbacks,
/// minute clock, and text scaling.
/// </summary>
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

    protected InboxData UseInboxData(
        INotificationService service,
        Action<string, string?> onArchiveError)
    {
        var (reloadNonce, bumpReload) = UseReducer(0);

        // Reload via deps nonce so Retry / F5 always recover from AsyncValue.Error as well as Data.
        UseEffect(() =>
        {
            void OnThreadsChanged() => bumpReload(n => n + 1);
            service.ThreadsChanged += OnThreadsChanged;
            return () => service.ThreadsChanged -= OnThreadsChanged;
        }, service);

        var threadsResource = UseResource(
            ct => service.GetThreadsAsync(ct),
            [service, reloadNonce]);

        var threads = threadsResource.Match(
            loading: () => Array.Empty<NotificationThread>(),
            loaded: data => data,
            error: _ => Array.Empty<NotificationThread>(),
            reloading: previous => previous);

        var isLoading = threadsResource is AsyncValue<IReadOnlyList<NotificationThread>>.Loading;
        var isReloading = threadsResource is AsyncValue<IReadOnlyList<NotificationThread>>.Reloading;
        var loadError = threadsResource is AsyncValue<IReadOnlyList<NotificationThread>>.Error err
            ? err.Exception.Message
            : null;

        // Separate mutations so Archive/Mute errors show in a dismissible InfoBar instead of hiding the list.
        var archiveMutation = UseMutation<(string Id, bool IsArchived, string? RevertSelectionId), bool>(
            async (args, ct) =>
            {
                await service.SetArchivedAsync(args.Id, args.IsArchived, ct);
                return true;
            },
            new MutationOptions<(string Id, bool IsArchived, string? RevertSelectionId), bool>
            {
                OnError = (_, args) => onArchiveError(args.Id, args.RevertSelectionId),
            });

        var muteMutation = UseMutation<(string Id, bool IsMuted), bool>(
            async (args, ct) =>
            {
                await service.SetMutedAsync(args.Id, args.IsMuted, ct);
                return true;
            });

        var reload = UseMemo<Action>(() => () => bumpReload(n => n + 1));
        var dismissError = UseStableCallback(() =>
        {
            archiveMutation.Reset();
            muteMutation.Reset();
        });
        var runArchive = UseMemo<Action<string, bool, string?>>(
            () => (id, archived, revertId) => _ = archiveMutation.RunAsync((id, archived, revertId)));
        var runMute = UseMemo<Action<string, bool>>(
            () => (id, muted) => _ = muteMutation.RunAsync((id, muted)));

        return new InboxData(
            Threads: threads,
            IsLoading: isLoading,
            IsReloading: isReloading,
            LoadError: loadError,
            MutationError: archiveMutation.Error?.Message ?? muteMutation.Error?.Message,
            Reload: reload,
            RunArchive: runArchive,
            RunMute: runMute,
            DismissMutationError: dismissError);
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
            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            if (dq is null) return () => { };

            var timer = dq.CreateTimer();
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
        var initialScale = UseMemo(() => Math.Clamp(s_uiSettings.TextScaleFactor, 1.0, 2.25));
        var (scale, setScale) = UseState(initialScale);
        UseEffect(() =>
        {
            void OnChanged(UISettings sender, object _) =>
                setScale(Math.Clamp(sender.TextScaleFactor, 1.0, 2.25));

            s_uiSettings.TextScaleFactorChanged += OnChanged;
            return () => s_uiSettings.TextScaleFactorChanged -= OnChanged;
        }, Array.Empty<object>());
        return scale;
    }
}
