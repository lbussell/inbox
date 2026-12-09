using Inbox.Models;
using Inbox.Services;
using Microsoft.UI.Reactor.Core;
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
    public sealed record RecordArchived(string ThreadId, string? NextSelectionId, bool IsWide) : InboxAction;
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
        InboxAction.RecordArchived a => state with
        {
            SelectedThreadId = a.NextSelectionId ?? state.SelectedThreadId,
            LastArchivedId = a.ThreadId,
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
/// Base component providing reusable hooks for persistent settings, minute clock, and text scaling.
/// </summary>
internal abstract class InboxComponent : Component
{
    private static readonly UISettings s_uiSettings = new();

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
