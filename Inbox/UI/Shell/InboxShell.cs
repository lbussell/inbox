using Inbox.Models;
using Inbox.Services;
using Inbox.State;
using Inbox.UI.Detail;
using Inbox.UI.List;
using Inbox.UI.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hooks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.ViewManagement;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shell;

internal sealed class InboxShell : InboxComponent
{
    private const string SettingCompact = "InboxCompactDensity";
    private const string SettingSortOrder = "InboxSortOrder";

    private sealed class ShellHandlers
    {
        public Action<string> SelectThread = _ => { };
        public Action<string, bool> ToggleArchive = (_, _) => { };
        public Action<string, bool> ToggleMute = (_, _) => { };
        public Action UndoArchive = () => { };
        public Action FocusSearch = () => { };
        public Action ToggleNarrowSearch = () => { };
        public Action NavigateBack = () => { };
        public Action<bool> CyclePaneFocus = _ => { };
        public Action DismissMutationError = () => { };
        public bool CanNarrowBack;
    }

    public override Element Render()
    {
        var services = UseContext(ServiceRegistration.ServicesContext);
        var queryCache = UseContext(AppContexts.QueryCache);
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
        var (reloadNonce, bumpReload) = UseReducer(0);

#if DEBUG
        var (observedExternalTheme, setObservedExternalTheme) = UseState<ElementTheme?>(null);
        var observedExternalThemeRef = UseRef<ElementTheme?>(null);
        observedExternalThemeRef.Current = observedExternalTheme;
#endif

        var searchBoxRef = this.UseElementRef<AutoSuggestBox>();
        var listViewRef = this.UseElementRef<ListView>();
        var detailFocusRef = this.UseElementRef<Control>();
        var currentWindowRef = UseRef<ReactorWindow?>(null);
        currentWindowRef.Current = currentWindow;
        var handlersRef = UseRef(new ShellHandlers());

        // Reload via deps nonce so Retry / F5 always recover from AsyncValue.Error as well as Data.
        UseEffect(() =>
        {
            void OnThreadsChanged() => bumpReload(n => n + 1);
            notificationService.ThreadsChanged += OnThreadsChanged;
            return () => notificationService.ThreadsChanged -= OnThreadsChanged;
        }, notificationService);

        var threadsResource = UseResource(
            ct => notificationService.GetThreadsAsync(ct),
            queryCache,
            [notificationService, reloadNonce]);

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

        // Separate mutations so Archive/Mute errors appear in a dismissible InfoBar instead of hiding the list.
        // No InvalidateKeys needed: service.ThreadsChanged already bumps reloadNonce once on success.
        var archiveMutation = UseMutation<(string Id, bool IsArchived, string? RevertSelectionId), bool>(
            async (args, ct) =>
            {
                await notificationService.SetArchivedAsync(args.Id, args.IsArchived, ct);
                return true;
            },
            new MutationOptions<(string Id, bool IsArchived, string? RevertSelectionId), bool>
            {
                OnError = (_, args) =>
                {
                    if (args.RevertSelectionId is not null)
                    {
                        dispatch(new InboxAction.SetSelectedId(args.RevertSelectionId));
                    }
                },
            });

        var muteMutation = UseMutation<(string Id, bool IsMuted), bool>(
            async (args, ct) =>
            {
                await notificationService.SetMutedAsync(args.Id, args.IsMuted, ct);
                return true;
            });

        var mutationError = archiveMutation.Error?.Message ?? muteMutation.Error?.Message;

        var visibleThreads = UseMemo(
            () => ThreadSearch.Filter(threads, uiState.ActiveFilter, uiState.ActiveSourceFilter, uiState.SearchQuery),
            threads,
            uiState.ActiveFilter,
            uiState.ActiveSourceFilter?.ToString() ?? "",
            uiState.SearchQuery);

        var effectiveSelectedId = uiState.SelectedThreadId;
        if (visibleThreads.Count > 0 &&
            (effectiveSelectedId is null || !visibleThreads.Any(t => t.Id == effectiveSelectedId)))
        {
            effectiveSelectedId = visibleThreads[0].Id;
        }
        else if (visibleThreads.Count == 0)
        {
            effectiveSelectedId = null;
        }

        var selectedThread = effectiveSelectedId is not null
            ? visibleThreads.FirstOrDefault(t => t.Id == effectiveSelectedId)
            : null;

        static void EnqueueFocus(Func<Control?> getTarget)
        {
            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                getTarget()?.Focus(FocusState.Programmatic);
            });
        }

        // Refresh latest-render handler implementations in the ref so memoized delegates stay stable.
        var h = handlersRef.Current;
        h.CanNarrowBack = !isWideLayout && uiState.NarrowShowDetail;

        h.FocusSearch = () =>
        {
            if (!isWideLayout && !uiState.NarrowSearchOpen)
            {
                dispatch(new InboxAction.SetNarrowSearchOpen(true));
            }
            EnqueueFocus(() => searchBoxRef.Current);
        };

        h.ToggleNarrowSearch = () =>
        {
            if (uiState.NarrowSearchOpen)
                dispatch(new InboxAction.SetNarrowSearchOpen(false));
            else
                h.FocusSearch();
        };

        h.SelectThread = id =>
        {
            dispatch(new InboxAction.SelectThread(id, !isWideLayout));
            if (!isWideLayout)
            {
                EnqueueFocus(() => detailFocusRef.Current);
            }
        };

        h.ToggleMute = (id, muted) => _ = muteMutation.RunAsync((id, muted));

        h.ToggleArchive = (id, isArchived) =>
        {
            var title = threads.FirstOrDefault(t => t.Id == id)?.Title ?? "Notification";
            string? nextSelectionId = null;
            if (id == effectiveSelectedId && visibleThreads.Count > 1)
            {
                for (var i = 0; i < visibleThreads.Count; i++)
                {
                    if (visibleThreads[i].Id == id)
                    {
                        nextSelectionId = i + 1 < visibleThreads.Count
                            ? visibleThreads[i + 1].Id
                            : visibleThreads[i - 1].Id;
                        break;
                    }
                }
            }

            if (isArchived)
            {
                dispatch(new InboxAction.RecordArchived(id, nextSelectionId, isWideLayout));
                announce.Announce($"Archived {title}. Press Ctrl+Z to undo.");
            }
            else
            {
                dispatch(new InboxAction.ClearLastArchived(id));
                announce.Announce($"Restored {title} to Inbox.");
            }

            _ = archiveMutation.RunAsync((id, isArchived, effectiveSelectedId));
            EnqueueFocus(() => listViewRef.Current);
        };

        h.UndoArchive = () =>
        {
            if (uiState.LastArchivedId is not { } undoId) return;
            var title = threads.FirstOrDefault(t => t.Id == undoId)?.Title ?? "Notification";
            dispatch(new InboxAction.ClearLastArchived(undoId));
            dispatch(new InboxAction.SetSelectedId(undoId));
            _ = archiveMutation.RunAsync((undoId, false, null));
            announce.Announce($"Restored {title} to Inbox.");
            EnqueueFocus(() => listViewRef.Current);
        };

        h.NavigateBack = () =>
        {
            dispatch(new InboxAction.CloseNarrowDetail());
            EnqueueFocus(() => listViewRef.Current);
        };

        h.CyclePaneFocus = reverse =>
        {
            var targets = new List<Control>();
            if (searchBoxRef.Current is { } sb && (isWideLayout || uiState.NarrowSearchOpen))
                targets.Add(sb);
            if (listViewRef.Current is { } lv && (isWideLayout || !uiState.NarrowShowDetail))
                targets.Add(lv);
            if (detailFocusRef.Current is { } df && (isWideLayout || uiState.NarrowShowDetail))
                targets.Add(df);

            if (targets.Count == 0) return;

            var xamlRoot = (currentWindowRef.Current ?? ReactorApp.PrimaryWindow)?.NativeWindow.Content?.XamlRoot;
            var focused = xamlRoot is not null
                ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xamlRoot) as DependencyObject
                : null;
            var currentIdx = -1;
            if (focused is not null)
            {
                for (var i = 0; i < targets.Count; i++)
                {
                    if (IsDescendantOrSelf(focused, targets[i]))
                    {
                        currentIdx = i;
                        break;
                    }
                }
            }

            var nextIdx = currentIdx < 0
                ? 0
                : (currentIdx + (reverse ? -1 : 1) + targets.Count) % targets.Count;
            targets[nextIdx].Focus(FocusState.Programmatic);
        };

        h.DismissMutationError = () =>
        {
            archiveMutation.Reset();
            muteMutation.Reset();
        };

        // Stable identity callbacks & commands built via UseMemo so child Component<TProps> can skip renders.
        var actions = UseMemo(() => new InboxActions(
            SelectThread: id => handlersRef.Current.SelectThread(id),
            SetFilter: f => dispatch(new InboxAction.SetFilter(f)),
            SetSourceFilter: s => dispatch(new InboxAction.SetSourceFilter(s)),
            ClearFilters: () => dispatch(new InboxAction.ClearFilters()),
            ToggleMute: (id, muted) => handlersRef.Current.ToggleMute(id, muted),
            ToggleArchive: (id, archived) => handlersRef.Current.ToggleArchive(id, archived),
            SetSortOrder: setSortOrder));

        var onSearchQueryChanged = UseMemo<Action<string>>(() => q => dispatch(new InboxAction.SetSearchQuery(q)));
        var onToggleNarrowSearch = UseMemo<Action>(() => () => handlersRef.Current.ToggleNarrowSearch());
        var onNavigateBack = UseMemo<Action>(() => () => handlersRef.Current.NavigateBack());
        var onDismissMutationError = UseMemo<Action>(() => () => handlersRef.Current.DismissMutationError());

        var refreshCommand = UseMemo(() => new Command
        {
            Label = "Refresh",
            Accelerator = Accelerator(VirtualKey.F5, VirtualKeyModifiers.None),
            Execute = () => bumpReload(n => n + 1),
        });

        var searchCommand = UseMemo(() => new Command
        {
            Label = "Search",
            Accelerator = Accelerator(VirtualKey.F, VirtualKeyModifiers.Control),
            Execute = () => handlersRef.Current.FocusSearch(),
        });

        var searchAltCommand = UseMemo(() => new Command
        {
            Label = "Search",
            Accelerator = Accelerator(VirtualKey.E, VirtualKeyModifiers.Control),
            Execute = () => handlersRef.Current.FocusSearch(),
        });

        var canUndo = uiState.LastArchivedId is not null;
        var undoCommand = UseMemo(() => new Command
        {
            Label = "Undo archive",
            Accelerator = Accelerator(VirtualKey.Z, VirtualKeyModifiers.Control),
            CanExecute = canUndo,
            Execute = () => handlersRef.Current.UndoArchive(),
        }, canUndo);

        var nextPaneCommand = UseMemo(() => new Command
        {
            Label = "Next pane",
            Accelerator = Accelerator(VirtualKey.F6, VirtualKeyModifiers.None),
            Execute = () => handlersRef.Current.CyclePaneFocus(false),
        });

        var prevPaneCommand = UseMemo(() => new Command
        {
            Label = "Previous pane",
            Accelerator = Accelerator(VirtualKey.F6, VirtualKeyModifiers.Shift),
            Execute = () => handlersRef.Current.CyclePaneFocus(true),
        });

        var canNarrowBack = !isWideLayout && uiState.NarrowShowDetail;
        var backCommand = UseMemo(() => new Command
        {
            Label = "Back",
            Accelerator = Accelerator(VirtualKey.Left, VirtualKeyModifiers.Menu),
            CanExecute = canNarrowBack,
            Execute = () => handlersRef.Current.NavigateBack(),
        }, canNarrowBack);

        var searchWidth = isUltrawideLayout ? 440 : isLargeLayout ? 380 : 280;
        var listWidth = isUltrawideLayout ? 440 : isLargeLayout ? 380 : 340;
        var detailAvailableWidth = isWideLayout ? Math.Max(320, windowWidth - listWidth) : windowWidth;

        var titleBarTheme = WindowTitleBarTheme.UseDefaultAppMode;
#if DEBUG
        titleBarTheme = observedExternalTheme switch
        {
            ElementTheme.Dark => WindowTitleBarTheme.Dark,
            ElementTheme.Light => WindowTitleBarTheme.Light,
            _ => WindowTitleBarTheme.UseDefaultAppMode,
        };

        // Reset any Debug DevTools theme pin back to Default when Windows OS colors actually change.
        UseEffect(() =>
        {
            var uiSettings = new UISettings();
            void OnColorValuesChanged(UISettings _, object __)
            {
                if (observedExternalThemeRef.Current is null) return;
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                void Reset()
                {
                    if ((currentWindowRef.Current ?? ReactorApp.PrimaryWindow)?.NativeWindow.Content is FrameworkElement wc)
                    {
                        wc.RequestedTheme = ElementTheme.Default;
                    }
                    setObservedExternalTheme(null);
                }
                if (dq is not null && !dq.HasThreadAccess) dq.TryEnqueue(Reset);
                else Reset();
            }
            uiSettings.ColorValuesChanged += OnColorValuesChanged;
            return () => uiSettings.ColorValuesChanged -= OnColorValuesChanged;
        }, Array.Empty<object>());
#endif

        var titleBar = Component<InboxTitleBar, InboxTitleBarProps>(
            new InboxTitleBarProps(
                SearchQuery: uiState.SearchQuery,
                OnSearchQueryChanged: onSearchQueryChanged,
                IsWideLayout: isWideLayout,
                SearchWidth: searchWidth,
                NarrowSearchOpen: uiState.NarrowSearchOpen,
                OnToggleNarrowSearch: onToggleNarrowSearch,
                ShowBackButton: canNarrowBack,
                OnBackRequested: onNavigateBack,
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
                IsLoading: isLoading,
                IsReloading: isReloading,
                LoadError: loadError,
                MutationError: mutationError,
                OnDismissMutationError: onDismissMutationError,
                IsNarrowLayout: !isWideLayout,
                IsNarrowSearchOpen: uiState.NarrowSearchOpen,
                IsCompactDensity: isCompactDensity,
                Now: now,
                ListRef: listViewRef,
                RefreshCommand: refreshCommand,
                Actions: actions));

        var detailKey = $"{selectedThread?.Id ?? (isLoading ? "loading" : "empty")}:{uiState.ActiveSourceFilter?.ToString() ?? "all"}";
        var detailPane = Component<NotificationDetailPane, NotificationDetailPaneProps>(
            new NotificationDetailPaneProps(
                Thread: selectedThread,
                InitialSourceFilter: uiState.ActiveSourceFilter,
                IsLoading: isLoading,
                IsNarrowLayout: !isWideLayout,
                AvailableWidth: detailAvailableWidth,
                TextScaleFactor: textScaleFactor,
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
            uiState.NarrowShowDetail && selectedThread is not null,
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
#if DEBUG
                    fe.ActualThemeChanged += (sender, _) =>
                    {
                        var actual = sender.ActualTheme;
                        if (actual != ElementTheme.Light && actual != ElementTheme.Dark) return;
                        var win = currentWindowRef.Current ?? ReactorApp.PrimaryWindow;
                        if (win?.NativeWindow.Content is FrameworkElement wc && wc.ActualTheme != actual)
                        {
                            wc.RequestedTheme = actual;
                            setObservedExternalTheme(actual);
                        }
                        else if (observedExternalThemeRef.Current is not null)
                        {
                            setObservedExternalTheme(actual);
                        }
                    };
#endif
                    fe.AddHandler(
                        UIElement.PointerPressedEvent,
                        new PointerEventHandler((_, e) =>
                        {
                            if (handlersRef.Current.CanNarrowBack &&
                                e.GetCurrentPoint(null).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
                            {
                                handlersRef.Current.NavigateBack();
                                e.Handled = true;
                            }
                        }),
                        handledEventsToo: true);
                }
            })
            .OnPreviewKeyDown((_, e) =>
            {
                if (e.Key == VirtualKey.Escape && handlersRef.Current.CanNarrowBack)
                {
                    var xamlRoot = (currentWindowRef.Current ?? ReactorApp.PrimaryWindow)?.NativeWindow.Content?.XamlRoot;
                    var focused = xamlRoot is not null
                        ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xamlRoot)
                        : null;
                    if (focused is not Microsoft.UI.Xaml.Controls.TextBox and not Microsoft.UI.Xaml.Controls.AutoSuggestBox)
                    {
                        handlersRef.Current.NavigateBack();
                        e.Handled = true;
                    }
                }
            });

        return CommandHost(
            [refreshCommand, searchCommand, searchAltCommand, undoCommand, nextPaneCommand, prevPaneCommand, backCommand],
            shell);
    }

    private static bool IsDescendantOrSelf(DependencyObject candidate, DependencyObject ancestor)
    {
        for (var current = candidate; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }
        return false;
    }
}
