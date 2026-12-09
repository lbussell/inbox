using Inbox.Models;
using Inbox.Services;
using Inbox.State;
using Inbox.UI.Detail;
using Inbox.UI.List;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hooks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shell;

internal sealed partial class InboxShell : InboxComponent
{
    private const string SettingCompact = "InboxCompactDensity";
    private const string SettingSortOrder = "InboxSortOrder";

    public override Element Render()
    {
        var services = UseContext(ServiceRegistration.ServicesContext);
        var notificationService = services.GetRequiredService<INotificationService>();
        var settingsStore = services.GetRequiredService<ISettingsStore>();
        var currentWindow = UseWindow();
        var announce = UseAnnounce();

        // Single resize subscription driving all responsive breakpoints.
        var (windowWidth, _) = UseWindowSize();
        var isWideLayout = windowWidth >= 860;
        var isLargeLayout = windowWidth >= 1008;
        var isUltrawideLayout = windowWidth >= 1600;

        var now = UseMinuteClock();
        var textScaleFactor = UseTextScaleFactor();
        var (isCompactDensity, setIsCompactDensity) = UseSetting(settingsStore, SettingCompact, false);
        var (sortOrder, setSortOrder) = UseSetting(settingsStore, SettingSortOrder, ActivitySortOrder.Chronological);
        var (uiState, dispatch) = UseReducer<InboxUiState, InboxAction>(InboxReducer.Reduce, InboxUiState.Initial);

        var searchBoxRef = this.UseElementRef<AutoSuggestBox>();
        var listViewRef = this.UseElementRef<ListView>();
        var detailFocusRef = this.UseElementRef<Control>();
        var currentWindowRef = UseRef<ReactorWindow?>(null);
        currentWindowRef.Current = currentWindow;
        var canNarrowBackRef = UseRef(false);

        var data = UseInboxData(
            notificationService,
            onArchiveError: (failedId, revertSelectionId) =>
            {
                dispatch(new InboxAction.ClearLastArchived(failedId));
                if (revertSelectionId is not null)
                {
                    dispatch(new InboxAction.SetSelectedId(revertSelectionId));
                }
            });

        var visibleThreads = UseMemo(
            () => ThreadSearch.Filter(data.Threads, uiState.ActiveFilter, uiState.ActiveSourceFilter, uiState.SearchQuery),
            data.Threads,
            uiState.ActiveFilter,
            uiState.ActiveSourceFilter?.ToString() ?? "",
            uiState.SearchQuery);

        var effectiveSelectedId = InboxSelectors.ResolveSelectedId(visibleThreads, uiState.SelectedThreadId);
        var selectedThread = effectiveSelectedId is not null
            ? visibleThreads.FirstOrDefault(t => t.Id == effectiveSelectedId)
            : null;

        var canNarrowBack = !isWideLayout && uiState.NarrowShowDetail && selectedThread is not null;
        canNarrowBackRef.Current = canNarrowBack;

        // Stable identity callbacks so child Component<TProps> can skip unnecessary re-renders.
        var focusSearch = UseStableCallback(() =>
        {
            if (!isWideLayout && !uiState.NarrowSearchOpen)
            {
                dispatch(new InboxAction.SetNarrowSearchOpen(true));
            }
            PaneFocus.Enqueue(() => searchBoxRef.Current);
        });

        var toggleNarrowSearch = UseStableCallback(() =>
        {
            if (uiState.NarrowSearchOpen)
                dispatch(new InboxAction.SetNarrowSearchOpen(false));
            else
                focusSearch();
        });

        var selectThread = UseStableCallback<string>(id =>
        {
            dispatch(new InboxAction.SelectThread(id, !isWideLayout));
            if (!isWideLayout)
            {
                PaneFocus.Enqueue(() => detailFocusRef.Current);
            }
        });

        var toggleMute = UseStableCallback<string, bool>((id, muted) =>
        {
            var title = data.Threads.FirstOrDefault(t => t.Id == id)?.Title ?? "Notification";
            data.RunMute(id, muted);
            announce.Announce(muted ? $"Muted {title}." : $"Unmuted {title}.");
        });

        var toggleArchive = UseStableCallback<string, bool>((id, isArchived) =>
        {
            var title = data.Threads.FirstOrDefault(t => t.Id == id)?.Title ?? "Notification";
            var nextSelectionId = InboxSelectors.FindNextSelectionAfterRemoval(
                visibleThreads,
                id,
                effectiveSelectedId);

            dispatch(new InboxAction.ThreadRemovedFromView(id, nextSelectionId, isWideLayout, isArchived));
            announce.Announce(isArchived
                ? $"Archived {title}. Press Ctrl+Z to undo."
                : $"Restored {title} to Inbox.");

            data.RunArchive(id, isArchived, effectiveSelectedId);
            PaneFocus.Enqueue(() => listViewRef.Current);
        });

        var undoArchive = UseStableCallback(() =>
        {
            if (uiState.LastArchivedId is not { } undoId) return;
            var title = data.Threads.FirstOrDefault(t => t.Id == undoId)?.Title ?? "Notification";
            dispatch(new InboxAction.ClearLastArchived(undoId));
            dispatch(new InboxAction.SetSelectedId(undoId));
            data.RunArchive(undoId, false, null);
            announce.Announce($"Restored {title} to Inbox.");
            PaneFocus.Enqueue(() => listViewRef.Current);
        });

        var navigateBack = UseStableCallback(() =>
        {
            dispatch(new InboxAction.CloseNarrowDetail());
            PaneFocus.Enqueue(() => listViewRef.Current);
        });

        var cyclePaneFocus = UseStableCallback<bool>(reverse =>
        {
            var targets = new List<Control>(3);
            if (searchBoxRef.Current is { } sb && (isWideLayout || uiState.NarrowSearchOpen))
                targets.Add(sb);
            if (listViewRef.Current is { } lv && (isWideLayout || !uiState.NarrowShowDetail))
                targets.Add(lv);
            if (detailFocusRef.Current is { } df && (isWideLayout || uiState.NarrowShowDetail))
                targets.Add(df);

            PaneFocus.Cycle(currentWindowRef.Current, targets, reverse);
        });

        var onSearchQueryChanged = UseMemo<Action<string>>(() => q => dispatch(new InboxAction.SetSearchQuery(q)));
        var actions = UseMemo(() => new InboxActions(
            SelectThread: selectThread,
            SetFilter: f => dispatch(new InboxAction.SetFilter(f)),
            SetSourceFilter: s => dispatch(new InboxAction.SetSourceFilter(s)),
            ClearFilters: () => dispatch(new InboxAction.ClearFilters()),
            ToggleMute: toggleMute,
            ToggleArchive: toggleArchive,
            SetSortOrder: setSortOrder));

        // Declarative keyboard commands built via UseMemo (sync commands don't need UseCommand hook slots).
        var refreshCommand = UseMemo(() => new Command
        {
            Label = "Refresh",
            Accelerator = Accelerator(VirtualKey.F5, VirtualKeyModifiers.None),
            Execute = data.Reload,
        });

        var searchCommand = UseMemo(() => new Command
        {
            Label = "Search",
            Accelerator = Accelerator(VirtualKey.F, VirtualKeyModifiers.Control),
            Execute = focusSearch,
        });

        var searchAltCommand = UseMemo(() => new Command
        {
            Label = "Search",
            Accelerator = Accelerator(VirtualKey.E, VirtualKeyModifiers.Control),
            Execute = focusSearch,
        });

        var canUndo = uiState.LastArchivedId is not null;
        var undoCommand = UseMemo(() => new Command
        {
            Label = "Undo archive",
            Accelerator = Accelerator(VirtualKey.Z, VirtualKeyModifiers.Control),
            CanExecute = canUndo,
            Execute = undoArchive,
        }, canUndo);

        var nextPaneCommand = UseMemo(() => new Command
        {
            Label = "Next pane",
            Accelerator = Accelerator(VirtualKey.F6, VirtualKeyModifiers.None),
            Execute = () => cyclePaneFocus(false),
        });

        var prevPaneCommand = UseMemo(() => new Command
        {
            Label = "Previous pane",
            Accelerator = Accelerator(VirtualKey.F6, VirtualKeyModifiers.Shift),
            Execute = () => cyclePaneFocus(true),
        });

        var backCommand = UseMemo(() => new Command
        {
            Label = "Back",
            Accelerator = Accelerator(VirtualKey.Left, VirtualKeyModifiers.Menu),
            CanExecute = canNarrowBack,
            Execute = navigateBack,
        }, canNarrowBack);

        var searchWidth = isUltrawideLayout ? 440 : isLargeLayout ? 380 : 280;
        var listWidth = isUltrawideLayout ? 440 : isLargeLayout ? 380 : 340;
        var detailAvailableWidth = isWideLayout ? Math.Max(320, windowWidth - listWidth) : windowWidth;
        var useSourceDropdown = InboxSelectors.ShouldUseSourceDropdown(
            selectedThread,
            detailAvailableWidth,
            !isWideLayout,
            textScaleFactor);

        var (titleBarTheme, wireDevtoolsTheme) = UseDevtoolsThemeSync(currentWindowRef);

        var titleBar = Component<InboxTitleBar, InboxTitleBarProps>(
            new InboxTitleBarProps(
                SearchQuery: uiState.SearchQuery,
                OnSearchQueryChanged: onSearchQueryChanged,
                IsWideLayout: isWideLayout,
                SearchWidth: searchWidth,
                NarrowSearchOpen: uiState.NarrowSearchOpen,
                OnToggleNarrowSearch: toggleNarrowSearch,
                ShowBackButton: canNarrowBack,
                OnBackRequested: navigateBack,
                IsCompactDensity: isCompactDensity,
                OnCompactDensityChanged: setIsCompactDensity,
                PreferredTheme: titleBarTheme,
                SearchBoxRef: searchBoxRef));

        var listPane = Component<NotificationListPane, NotificationListPaneProps>(
            new NotificationListPaneProps(
                VisibleThreads: visibleThreads,
                SelectedThreadId: effectiveSelectedId,
                ActiveFilter: uiState.ActiveFilter,
                ActiveSourceFilter: uiState.ActiveSourceFilter,
                SearchQuery: uiState.SearchQuery,
                IsLoading: data.IsLoading,
                IsReloading: data.IsReloading,
                LoadError: data.LoadError,
                MutationError: data.MutationError,
                OnDismissMutationError: data.DismissMutationError,
                IsNarrowLayout: !isWideLayout,
                IsNarrowSearchOpen: uiState.NarrowSearchOpen,
                IsCompactDensity: isCompactDensity,
                Now: now,
                ListRef: listViewRef,
                RefreshCommand: refreshCommand,
                Actions: actions));

        var detailKey = $"{selectedThread?.Id ?? (data.IsLoading ? "loading" : "empty")}:{uiState.ActiveSourceFilter?.ToString() ?? "all"}";
        var detailPane = Component<NotificationDetailPane, NotificationDetailPaneProps>(
            new NotificationDetailPaneProps(
                Thread: selectedThread,
                InitialSourceFilter: uiState.ActiveSourceFilter,
                IsLoading: data.IsLoading,
                IsNarrowLayout: !isWideLayout,
                UseSourceDropdown: useSourceDropdown,
                HasAnyVisibleThreads: visibleThreads.Count > 0,
                SortOrder: sortOrder,
                Now: now,
                DetailFocusRef: detailFocusRef,
                Actions: actions))
            .WithKey(detailKey);

        var workspace = MasterDetailLayout.Build(
            listPane,
            detailPane,
            isWideLayout,
            canNarrowBack,
            listWidth);

        var shell = Grid(
            columns: [GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Star(1)],
            titleBar.Grid(0, 0),
            workspace.Grid(1, 0),
            announce.Region)
            .OnMount(el =>
            {
                if (el is FrameworkElement fe)
                {
                    wireDevtoolsTheme(fe);
                    fe.AddHandler(
                        UIElement.PointerPressedEvent,
                        new PointerEventHandler((_, e) =>
                        {
                            if (canNarrowBackRef.Current &&
                                e.GetCurrentPoint(null).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
                            {
                                navigateBack();
                                e.Handled = true;
                            }
                        }),
                        handledEventsToo: true);
                }
            })
            .OnPreviewKeyDown((_, e) =>
            {
                if (e.Key == VirtualKey.Escape &&
                    canNarrowBackRef.Current &&
                    !PaneFocus.IsTextInputFocused(currentWindowRef.Current))
                {
                    navigateBack();
                    e.Handled = true;
                }
            });

        return CommandHost(
            [refreshCommand, searchCommand, searchAltCommand, undoCommand, nextPaneCommand, prevPaneCommand, backCommand],
            shell);
    }
}
