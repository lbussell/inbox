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
using System.Globalization;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shell;

internal sealed partial class InboxShell : InboxComponent
{
    public override Element Render()
    {
        var services = UseContext(ServiceRegistration.ServicesContext);
        var service = services.GetRequiredService<INotificationService>();
        var settings = services.GetRequiredService<ISettingsStore>();
        var currentWindow = UseWindow();
        var announce = UseAnnounce();
        var (width, height) = UseWindowSize();
        var textScale = UseTextScaleFactor();
        // Leave room for the icon and gutters plus the scaled repository,
        // number and hover action. Fall back to one pane when neither fits.
        var listWidth = Math.Max(width >= 1600 ? 460 : width >= 1008 ? 400 : 356, 64 + 256 * textScale);
        var wide = width >= Math.Max(860, listWidth + 420 * textScale);
        var now = UseMinuteClock();
        var (sortOrder, setSortOrder) = UseSetting(settings, "InboxSortOrder", ActivitySortOrder.NewestFirst);
        var (ui, update) = UseReducer(new InboxUiState());
        var (filters, setFilters) = UseState(ThreadFilters.Empty);
        var (repositoryPickerOpen, setRepositoryPickerOpen) = UseState(false);
        var (error, reportError) = UseState<string?>(null);
        var today = DateOnly.FromDateTime(now.LocalDateTime);
        var (snapshot, refresh, lifetime) = UseInboxData(service, ui.Section, ui.Range, today);
        var progress = snapshot.Progress(ui.Section);
        var batch = UseRef<CancellationTokenSource?>(null);

        var searchRef = this.UseElementRef<AutoSuggestBox>();
        var listRef = this.UseElementRef<ListView>();
        var detailRef = this.UseElementRef<Control>();
        var windowRef = UseRef<ReactorWindow?>(null);
        windowRef.Current = currentWindow;
        var matches = UseMemo(() => ThreadSearch.Filter(snapshot.Threads, ui.Section, filters),
            snapshot.Threads, ui.Section, filters);
        var fullIndex = filters.IsActive || repositoryPickerOpen || ui.Section == InboxSection.Read;
        UseFullIndex(service, snapshot, ui.Section, fullIndex, lifetime);
        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var pending = UseFilterDetails(service, snapshot, ui.Section, filters, lifetime, ui.Range, today, firstDay);
        var checking = pending != DateGroup.None;
        if (!progress.CoversRange && snapshot.RefreshError == null)
            pending |= ThreadGroup.Pending(ui.Range, today, firstDay, progress.IndexedFrom);
        var list = UseMemo(() => InboxSelectors.Group(matches, now, pending), matches, now.Date, pending);
        var selected = matches.FirstOrDefault(t => t.Id == ui.SelectedThreadId) ?? matches.FirstOrDefault();
        var canGoBack = !wide && ui.NarrowShowDetail && selected != null;
        var backRef = UseRef(false);
        backRef.Current = canGoBack;

        async Task LoadDetails(IReadOnlyList<NotificationThread> rows, CancellationToken view)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime, view);
            try { await service.EnsureDetailsAsync(rows, request.Token); }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception e) { reportError(e.Message); }
        }

        var loadEarlier = UseStableCallback(async () =>
        {
            if (fullIndex || !progress.HasEarlier || snapshot.IsRefreshing || snapshot.RefreshError != null) return;
            try { await service.LoadEarlierAsync(ui.Section, false, lifetime); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception e) { reportError(e.Message); }
        });

        // An empty Today just after midnight shouldn't leave a blank inbox.
        // Skip completed, empty calendar groups only. Never chase another
        // page of a busy group without a scroll or an explicit user action.
        var emptyGroup = matches.Count == 0 && progress.HasLoadedAllPages && progress.HasEarlier &&
            !snapshot.IsRefreshing && snapshot.RefreshError == null && !fullIndex;
        UseEffect(() =>
        {
            if (emptyGroup) loadEarlier();
        }, emptyGroup, progress, ui.Section, lifetime);

        // Keep the current conversation in view when a new notification sorts above it.
        UseEffect(() =>
        {
            if (selected?.Id != ui.SelectedThreadId)
                update(s => s with { SelectedThreadId = selected?.Id, NarrowShowDetail = selected != null && s.NarrowShowDetail });
        }, selected?.Id, ui.SelectedThreadId);

        var focusSearch = UseStableCallback(() =>
        {
            if (!wide)
                update(s => s with { NarrowSearchOpen = true, NarrowShowDetail = false });
            PaneFocus.Enqueue(() => searchRef.Current);
        });
        var toggleSearch = UseStableCallback(() =>
        {
            if (ui.NarrowSearchOpen)
                update(s => s with { NarrowSearchOpen = false });
            else
                focusSearch();
        });
        var onSearch = UseStableCallback<string>(q => setFilters(filters with { Query = q }));
        var select = UseStableCallback<string>(id =>
        {
            update(s => s with { SelectedThreadId = id, NarrowShowDetail = !wide, NarrowSearchOpen = false });
            if (!wide) PaneFocus.Enqueue(() => detailRef.Current);
        });
        var navigateBack = UseStableCallback(() =>
        {
            update(s => s with { NarrowShowDetail = false });
            PaneFocus.Enqueue(() => listRef.Current);
        });

        var move = UseStableCallback<NotificationThread, InboxSection>(async (thread, destination) =>
        {
            var next = InboxSelectors.AfterRemoval(matches, thread.Id);
            try
            {
                var moved = await service.MoveAsync(new[] { thread }, destination, lifetime);
                if (lifetime.IsCancellationRequested) return;
                if (moved == 0)
                {
                    announce.Announce("The notification changed before it could be moved.");
                    return;
                }
                if (selected?.Id == thread.Id)
                {
                    update(s => s.SelectedThreadId == thread.Id || s.SelectedThreadId == null
                        ? s with { SelectedThreadId = next, NarrowShowDetail = false } : s);
                    PaneFocus.Enqueue(() => listRef.Current);
                }
                announce.Announce($"Moved {thread.Reference} to {destination}.");
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception e) { reportError(e.Message); }
        });
        var moveAll = UseStableCallback(async () =>
        {
            if (ui.Section != InboxSection.Read || batch.Current != null ||
                !progress.CoversRange || snapshot.IsRefreshing || checking || snapshot.RefreshError != null ||
                snapshot.PendingMoves > 0 || matches.Count == 0) return;

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            batch.Current = cancellation;
            try
            {
                var moved = await service.MoveAsync(matches, InboxSection.Done, cancellation.Token);
                announce.Announce(moved == 1 ? "Moved one notification to Done." : $"Moved {moved:N0} notifications to Done.");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception e) { reportError(e.Message); }
            finally { batch.Current = null; }
        });
        var actions = UseMemo(() => new InboxActions(
            SelectThread: select,
            SetSection: section => update(s => s with
            {
                Section = section, NarrowShowDetail = false,
            }),
            SetFilters: setFilters,
            SetRange: range => update(s => s with
            {
                Range = range, SelectedThreadId = null, NarrowShowDetail = false,
            }),
            SetRepositoryPickerOpen: setRepositoryPickerOpen,
            LoadEarlier: loadEarlier,
            LoadDetails: LoadDetails,
            Move: move,
            MoveAllToDone: moveAll,
            CancelMoves: () => batch.Current?.Cancel(),
            SetSortOrder: setSortOrder,
            ReportError: reportError), service, lifetime);

        var cycle = UseStableCallback<bool>(reverse =>
        {
            var targets = new List<Control>(3);
            if (searchRef.Current is { } sb && (wide || ui.NarrowSearchOpen)) targets.Add(sb);
            if (listRef.Current is { } lv && !canGoBack) targets.Add(lv);
            if (detailRef.Current is { } df && (wide || canGoBack)) targets.Add(df);
            PaneFocus.Cycle(windowRef.Current, targets, reverse);
        });

        var refreshCommand = UseMemo(() => new Command
        {
            Label = "Refresh",
            Accelerator = Accelerator(VirtualKey.F5, VirtualKeyModifiers.None),
            Execute = refresh,
        });
        var searchCommand = UseMemo(() => new Command
        {
            Label = "Search",
            Accelerator = Accelerator(VirtualKey.F, VirtualKeyModifiers.Control),
            Execute = focusSearch,
        });
        var altSearchCommand = UseMemo(() => new Command
        {
            Label = "Search",
            Accelerator = Accelerator(VirtualKey.E, VirtualKeyModifiers.Control),
            Execute = focusSearch,
        });
        var nextPaneCommand = UseMemo(() => new Command
        {
            Label = "Next pane",
            Accelerator = Accelerator(VirtualKey.F6, VirtualKeyModifiers.None),
            Execute = () => cycle(false),
        });
        var previousPaneCommand = UseMemo(() => new Command
        {
            Label = "Previous pane",
            Accelerator = Accelerator(VirtualKey.F6, VirtualKeyModifiers.Shift),
            Execute = () => cycle(true),
        });
        var backCommand = UseMemo(() => new Command
        {
            Label = "Back",
            Accelerator = Accelerator(VirtualKey.Left, VirtualKeyModifiers.Menu),
            CanExecute = canGoBack,
            Execute = navigateBack,
        }, canGoBack);

        var (titleBarTheme, wireDevtoolsTheme) = UseDevtoolsThemeSync(windowRef);
        var titleBar = Component<InboxTitleBar, InboxTitleBarProps>(
            new InboxTitleBarProps(filters.Query, onSearch, wide, width >= 1008 ? 400 : 300,
                ui.NarrowSearchOpen, toggleSearch, canGoBack, navigateBack, titleBarTheme, searchRef));

        var listPane = Component<NotificationListPane, NotificationListPaneProps>(
            new NotificationListPaneProps(snapshot, list, selected?.Id, ui.Section, ui.Range, filters, checking, error,
                !wide, textScale, now, listRef, refreshCommand, actions));

        var detailThread = wide || canGoBack ? selected : null;
        var layout = DetailLayout.For(wide ? width - listWidth : width, height, textScale);
        var detailPane = Component<NotificationDetailPane, NotificationDetailPaneProps>(
            new NotificationDetailPaneProps(detailThread, service, snapshot.ConversationRevision,
                !wide, layout, sortOrder, now, detailRef, actions));

        var workspace = MasterDetailLayout.Build(listPane, detailPane, wide, canGoBack, listWidth);
        var shell = Grid(
            columns: [GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Star(1)],
            titleBar.Grid(0, 0),
            workspace.Grid(1, 0),
            announce.Region)
            .OnMount(fe =>
            {
                wireDevtoolsTheme(fe);
                fe.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
                {
                    if (backRef.Current &&
                        e.GetCurrentPoint(null).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
                    {
                        navigateBack();
                        e.Handled = true;
                    }
                }), handledEventsToo: true);
            })
            .OnPreviewKeyDown((_, e) =>
            {
                if (e.Key == VirtualKey.Escape && backRef.Current && !PaneFocus.IsTextInputFocused(windowRef.Current))
                {
                    navigateBack();
                    e.Handled = true;
                }
            });

        return CommandHost(
            [refreshCommand, searchCommand, altSearchCommand, nextPaneCommand, previousPaneCommand, backCommand],
            shell);
    }
}
