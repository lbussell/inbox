using Inbox.Models;
using Inbox.Services;
using Inbox.State;
using Inbox.UI.Detail;
using Inbox.UI.List;
using Inbox.UI.Shared;
using Inbox.UI.Shell;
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
using static Microsoft.UI.Reactor.Factories;

// Dependency Injection container is built once in ServiceRegistration.DefaultServiceProvider.
// Swap MockNotificationService in ServiceRegistration.ConfigureServices when real providers are ready.
ReactorApp.Run<App>(
    new WindowSpec
    {
        Title = "Unified Inbox",
        Width = 1280,
        Height = 820,
        MinWidth = 680,
        MinHeight = 540,
        Backdrop = BackdropChoice.Of(BackdropKind.Mica),
    },
    configure: _ => InboxTheme.Register());

sealed class App : Component
{
    public override Element Render() => Component<InboxShell>();
}

sealed class InboxShell : InboxComponent
{
    private const string ThreadsCacheKey = "inbox/threads";
    private const string SettingCompact = "InboxCompactDensity";
    private const string SettingSortOrder = "InboxSortOrder";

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
        var (observedExternalTheme, setObservedExternalTheme) = UseState<ElementTheme?>(null);

        var searchBoxRef = this.UseElementRef<AutoSuggestBox>();
        var listViewRef = this.UseElementRef<ListView>();
        var detailFocusRef = this.UseElementRef<Control>();
        var canNarrowBackRef = UseRef(false);
        var navigateBackRef = UseRef<Action>(() => { });

        // Data fetching via UseResource (cancels overlapping loads, separates Loading vs Reloading vs Error).
        UseEffect(() =>
        {
            void OnThreadsChanged() => queryCache.Invalidate(ThreadsCacheKey);
            notificationService.ThreadsChanged += OnThreadsChanged;
            return () => notificationService.ThreadsChanged -= OnThreadsChanged;
        }, notificationService);

        var threadsResource = UseResource(
            ct => notificationService.GetThreadsAsync(ct),
            queryCache,
            [notificationService],
            new ResourceOptions { CacheKey = ThreadsCacheKey });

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
        var archiveMutation = UseMutation<(string Id, bool IsArchived, string? RevertSelectionId), bool>(
            async (args, ct) =>
            {
                await notificationService.SetArchivedAsync(args.Id, args.IsArchived, ct);
                return true;
            },
            new MutationOptions<(string Id, bool IsArchived, string? RevertSelectionId), bool>
            {
                InvalidateKeys = [ThreadsCacheKey],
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
            },
            new MutationOptions<(string Id, bool IsMuted), bool>
            {
                InvalidateKeys = [ThreadsCacheKey],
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

        void FocusSearchBox()
        {
            if (!isWideLayout && !uiState.NarrowSearchOpen)
            {
                dispatch(new InboxAction.SetNarrowSearchOpen(true));
            }
            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                searchBoxRef.Current?.Focus(FocusState.Programmatic);
            });
        }

        void FocusList()
        {
            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                listViewRef.Current?.Focus(FocusState.Programmatic);
            });
        }

        void HandleToggleArchive(string id, bool isArchived)
        {
            var title = threads.FirstOrDefault(t => t.Id == id)?.Title ?? "Notification";
            string? nextSelectionId = null;
            if (id == effectiveSelectedId && visibleThreads.Count > 1)
            {
                var idx = -1;
                for (var i = 0; i < visibleThreads.Count; i++)
                {
                    if (visibleThreads[i].Id == id)
                    {
                        idx = i;
                        break;
                    }
                }
                if (idx >= 0)
                {
                    nextSelectionId = idx + 1 < visibleThreads.Count
                        ? visibleThreads[idx + 1].Id
                        : visibleThreads[idx - 1].Id;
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
            FocusList();
        }

        void HandleUndoArchive()
        {
            if (uiState.LastArchivedId is not { } undoId) return;
            var title = threads.FirstOrDefault(t => t.Id == undoId)?.Title ?? "Notification";
            dispatch(new InboxAction.ClearLastArchived(undoId));
            dispatch(new InboxAction.SetSelectedId(undoId));
            _ = archiveMutation.RunAsync((undoId, false, null));
            announce.Announce($"Restored {title} to Inbox.");
            FocusList();
        }

        void NavigateBackToList()
        {
            dispatch(new InboxAction.CloseNarrowDetail());
            FocusList();
        }

        void CyclePaneFocus(bool reverse)
        {
            var targets = new List<Control>();
            if (searchBoxRef.Current is { } sb && (isWideLayout || uiState.NarrowSearchOpen))
                targets.Add(sb);
            if (listViewRef.Current is { } lv && (isWideLayout || !uiState.NarrowShowDetail))
                targets.Add(lv);
            if (detailFocusRef.Current is { } df && (isWideLayout || uiState.NarrowShowDetail))
                targets.Add(df);

            if (targets.Count == 0) return;

            var xamlRoot = (currentWindow ?? ReactorApp.PrimaryWindow)?.NativeWindow.Content?.XamlRoot;
            var focused = xamlRoot is not null ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xamlRoot) as DependencyObject : null;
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
        }

        canNarrowBackRef.Current = !isWideLayout && uiState.NarrowShowDetail;
        navigateBackRef.Current = NavigateBackToList;

        // Declarative keyboard commands via UseCommand + CommandHost.
        var refreshCommand = UseCommand(new Command
        {
            Label = "Refresh",
            Accelerator = Accelerator(VirtualKey.F5, VirtualKeyModifiers.None),
            Execute = () => queryCache.Invalidate(ThreadsCacheKey),
        });

        var searchCommand = UseCommand(new Command
        {
            Label = "Search",
            Accelerator = Accelerator(VirtualKey.F, VirtualKeyModifiers.Control),
            Execute = FocusSearchBox,
        });

        var searchAltCommand = UseCommand(new Command
        {
            Label = "Search",
            Accelerator = Accelerator(VirtualKey.E, VirtualKeyModifiers.Control),
            Execute = FocusSearchBox,
        });

        var undoCommand = UseCommand(new Command
        {
            Label = "Undo archive",
            Accelerator = Accelerator(VirtualKey.Z, VirtualKeyModifiers.Control),
            CanExecute = uiState.LastArchivedId is not null,
            Execute = HandleUndoArchive,
        });

        var nextPaneCommand = UseCommand(new Command
        {
            Label = "Next pane",
            Accelerator = Accelerator(VirtualKey.F6, VirtualKeyModifiers.None),
            Execute = () => CyclePaneFocus(reverse: false),
        });

        var prevPaneCommand = UseCommand(new Command
        {
            Label = "Previous pane",
            Accelerator = Accelerator(VirtualKey.F6, VirtualKeyModifiers.Shift),
            Execute = () => CyclePaneFocus(reverse: true),
        });

        var backCommand = UseCommand(new Command
        {
            Label = "Back",
            Accelerator = Accelerator(VirtualKey.Left, VirtualKeyModifiers.Menu),
            CanExecute = !isWideLayout && uiState.NarrowShowDetail,
            Execute = NavigateBackToList,
        });

        var actions = UseMemo(
            () => new InboxActions(
                SelectThread: id => dispatch(new InboxAction.SelectThread(id, !isWideLayout)),
                SetFilter: f => dispatch(new InboxAction.SetFilter(f)),
                SetSourceFilter: s => dispatch(new InboxAction.SetSourceFilter(s)),
                ClearFilters: () => dispatch(new InboxAction.ClearFilters()),
                ToggleMute: (id, muted) => _ = muteMutation.RunAsync((id, muted)),
                ToggleArchive: HandleToggleArchive,
                SetSortOrder: setSortOrder),
            isWideLayout,
            effectiveSelectedId ?? "",
            visibleThreads);

        var searchWidth = isUltrawideLayout ? 440 : isLargeLayout ? 380 : 280;
        var listWidth = isUltrawideLayout ? 440 : isLargeLayout ? 380 : 340;

        var titleBarTheme = observedExternalTheme switch
        {
            ElementTheme.Dark => WindowTitleBarTheme.Dark,
            ElementTheme.Light => WindowTitleBarTheme.Light,
            _ => WindowTitleBarTheme.UseDefaultAppMode,
        };

        var titleBar = Component<InboxTitleBar, InboxTitleBarProps>(
            new InboxTitleBarProps(
                SearchQuery: uiState.SearchQuery,
                OnSearchQueryChanged: q => dispatch(new InboxAction.SetSearchQuery(q)),
                IsWideLayout: isWideLayout,
                SearchWidth: searchWidth,
                NarrowSearchOpen: uiState.NarrowSearchOpen,
                OnToggleNarrowSearch: () =>
                {
                    if (uiState.NarrowSearchOpen)
                        dispatch(new InboxAction.SetNarrowSearchOpen(false));
                    else
                        FocusSearchBox();
                },
                ShowBackButton: !isWideLayout && uiState.NarrowShowDetail,
                OnBackRequested: NavigateBackToList,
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
                OnDismissMutationError: () =>
                {
                    archiveMutation.Reset();
                    muteMutation.Reset();
                },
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

        void SyncExternalThemeOverride(FrameworkElement rootGrid)
        {
            var actual = rootGrid.ActualTheme;
            if (actual != ElementTheme.Light && actual != ElementTheme.Dark)
            {
                return;
            }

            // Follow Windows system theme by default; only sync Window.Content + TitleBar caption
            // when an external host tool (e.g. WinApp DevTools) overrides RequestedTheme on a subtree
            // below Window.Content, causing MicaBackdrop to diverge.
            var win = currentWindow ?? ReactorApp.PrimaryWindow;
            if (win?.NativeWindow.Content is FrameworkElement windowContent &&
                windowContent.ActualTheme != actual)
            {
                windowContent.RequestedTheme = actual;
                setObservedExternalTheme(actual);
            }
            else if (observedExternalTheme is not null)
            {
                setObservedExternalTheme(actual);
            }
        }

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
                    fe.ActualThemeChanged += (sender, _) => SyncExternalThemeOverride(sender);
                    fe.AddHandler(
                        UIElement.PointerPressedEvent,
                        new PointerEventHandler((_, e) =>
                        {
                            if (canNarrowBackRef.Current &&
                                e.GetCurrentPoint(null).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
                            {
                                navigateBackRef.Current();
                                e.Handled = true;
                            }
                        }),
                        handledEventsToo: true);
                }
            })
            .OnPreviewKeyDown((_, e) =>
            {
                if (e.Key == VirtualKey.Escape && canNarrowBackRef.Current)
                {
                    var xamlRoot = (currentWindow ?? ReactorApp.PrimaryWindow)?.NativeWindow.Content?.XamlRoot;
                    var focused = xamlRoot is not null ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xamlRoot) : null;
                    if (focused is not Microsoft.UI.Xaml.Controls.TextBox and not Microsoft.UI.Xaml.Controls.AutoSuggestBox)
                    {
                        navigateBackRef.Current();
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
