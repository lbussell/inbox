using Inbox.Models;
using Inbox.Services;
using Inbox.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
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
    configure: _ => { });

sealed class App : Component
{
    public override Element Render()
    {
        SourceVisuals.EnsureThemeResources();
        return Component<InboxShell>()
            .Provide(ServiceRegistration.ServicesContext, ServiceRegistration.DefaultServiceProvider)
            .Backdrop(BackdropKind.Mica);
    }
}

sealed class InboxShell : Component
{
    private const string SettingCompact = "InboxCompactDensity";
    private const string SettingSortOrder = "InboxSortOrder";

    private static T LoadSetting<T>(string key, T fallback)
    {
        try
        {
            var values = ApplicationData.Current.LocalSettings.Values;
            if (values.TryGetValue(key, out var raw))
            {
                if (typeof(T).IsEnum && raw is int intVal && Enum.IsDefined(typeof(T), intVal))
                {
                    return (T)Enum.ToObject(typeof(T), intVal);
                }
                if (raw is T typed)
                {
                    return typed;
                }
            }
        }
        catch
        {
            // Ignore when running without package identity.
        }
        return fallback;
    }

    private static void SaveSetting(string key, object value)
    {
        try
        {
            ApplicationData.Current.LocalSettings.Values[key] = value is Enum ? Convert.ToInt32(value) : value;
        }
        catch
        {
            // Ignore when running without package identity.
        }
    }

    private static readonly UISettings s_uiSettings = new();
    private static readonly ActivitySortOrder s_initialSortOrder = LoadSetting(SettingSortOrder, ActivitySortOrder.Chronological);
    private static readonly bool s_initialCompact = LoadSetting(SettingCompact, false);

    public override Element Render()
    {
        var services = UseContext(ServiceRegistration.ServicesContext);
        var notificationService = services.GetRequiredService<INotificationService>();
        var currentWindow = UseWindow();

        var (threads, setThreads) = UseState<IReadOnlyList<NotificationThread>>(Array.Empty<NotificationThread>());
        var (isLoading, setIsLoading) = UseState(true);
        var (isRefreshing, setIsRefreshing) = UseState(false);
        var (errorMessage, setErrorMessage) = UseState<string?>(null);
        var (selectedThreadId, setSelectedThreadId) = UseState<string?>(null);
        var (activeFilter, setActiveFilter) = UseState(InboxFilter.All);
        var (activeSourceFilter, setActiveSourceFilter) = UseState<NotificationSource?>(null);
        var (sortOrder, setSortOrder) = UseState(s_initialSortOrder);
        var (searchQuery, setSearchQuery) = UseState("");
        var (narrowSearchOpen, setNarrowSearchOpen) = UseState(false);
        var (observedActualTheme, setObservedActualTheme) = UseState<ElementTheme?>(null);
        var (isCompactDensity, setIsCompactDensity) = UseState(s_initialCompact);
        var (narrowShowDetail, setNarrowShowDetail) = UseState(false);
        var (openedViaKeyboard, setOpenedViaKeyboard) = UseState(false);
        var (windowWidth, setWindowWidth) = UseState(1280.0);
        var (textScaleFactor, setTextScaleFactor) = UseState(Math.Clamp(s_uiSettings.TextScaleFactor, 1.0, 2.25));
        var (clockTick, setClockTick) = UseState(DateTimeOffset.Now);

        var searchBoxRef = UseRef<AutoSuggestBox?>(null);
        var listViewRef = UseRef<ListView?>(null);
        var detailFocusRef = UseRef<Control?>(null);
        var windowWidthRef = UseRef(1280.0);
        var lastInputWasKeyboardRef = UseRef(false);
        var lastArchivedIdRef = UseRef<string?>(null);
        var canNarrowBackRef = UseRef(false);
        var navigateBackActionRef = UseRef<Action>(() => { });
        var currentWindowRef = UseRef<ReactorWindow?>(null);
        currentWindowRef.Current = currentWindow;

        var isWideLayout = UseBreakpoint(860);
        var isLargeLayout = UseBreakpoint(1008);
        var isUltrawideLayout = UseBreakpoint(1600);

        void SyncMicaAndCaptionToActualTheme(FrameworkElement rootGrid)
        {
            var actual = rootGrid.ActualTheme;
            if (actual != ElementTheme.Light && actual != ElementTheme.Dark)
            {
                return;
            }

            // Follow Windows system theme by default; if an external host tool (e.g. WinApp DevTools)
            // flips RequestedTheme on a subtree below Window.Content, sync Window.Content and TitleBar
            // caption buttons so MicaBackdrop and caption glyphs stay matched.
            var win = currentWindowRef.Current ?? ReactorApp.PrimaryWindow;
            if (win?.NativeWindow.Content is FrameworkElement windowContent &&
                windowContent.ActualTheme != actual)
            {
                windowContent.RequestedTheme = actual;
            }

            if (rootGrid.XamlRoot?.Content is FrameworkElement xamlRootContent &&
                xamlRootContent.ActualTheme != actual)
            {
                xamlRootContent.RequestedTheme = actual;
            }

            setObservedActualTheme(actual);
        }

        void UpdateCompactDensity(bool next)
        {
            SaveSetting(SettingCompact, next);
            setIsCompactDensity(next);
        }

        void UpdateSortOrder(ActivitySortOrder next)
        {
            SaveSetting(SettingSortOrder, next);
            setSortOrder(next);
        }

        async Task LoadThreadsAsync(bool showInitialSpinner, bool showRefreshSpinner = false)
        {
            if (showInitialSpinner) setIsLoading(true);
            if (showRefreshSpinner) setIsRefreshing(true);
            setErrorMessage(null);
            try
            {
                var loaded = await notificationService.GetThreadsAsync();
                setThreads(loaded);
                setClockTick(DateTimeOffset.Now);
            }
            catch (Exception ex)
            {
                setErrorMessage(ex.Message);
            }
            finally
            {
                if (showInitialSpinner) setIsLoading(false);
                if (showRefreshSpinner) setIsRefreshing(false);
            }
        }

        async Task RunMutationAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                setErrorMessage(ex.Message);
            }
        }

        // Subscribe to DI service updates (marshalled safely to UI DispatcherQueue for real async
        // background providers) and load initial data on mount.
        UseEffect(() =>
        {
            var uiQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            void OnChanged()
            {
                if (uiQueue is not null && !uiQueue.HasThreadAccess)
                {
                    uiQueue.TryEnqueue(() => _ = LoadThreadsAsync(showInitialSpinner: false));
                }
                else
                {
                    _ = LoadThreadsAsync(showInitialSpinner: false);
                }
            }

            notificationService.ThreadsChanged += OnChanged;
            _ = LoadThreadsAsync(showInitialSpinner: true);

            return () =>
            {
                notificationService.ThreadsChanged -= OnChanged;
            };
        }, notificationService);

        // Refresh relative timestamps ("6m", "18m") every 60s safely on the UI thread via DispatcherQueueTimer,
        // and respond live to Windows TextScaleFactor accessibility changes.
        UseEffect(() =>
        {
            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            if (dq is null) return () => { };

            var timer = dq.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(60);
            timer.IsRepeating = true;
            timer.Tick += (_, _) => setClockTick(DateTimeOffset.Now);
            timer.Start();

            void OnTextScaleChanged(UISettings sender, object _)
            {
                var scale = Math.Clamp(sender.TextScaleFactor, 1.0, 2.25);
                dq.TryEnqueue(() => setTextScaleFactor(scale));
            }
            s_uiSettings.TextScaleFactorChanged += OnTextScaleChanged;

            return () =>
            {
                timer.Stop();
                s_uiSettings.TextScaleFactorChanged -= OnTextScaleChanged;
            };
        }, Array.Empty<object>());

        var visibleThreads = UseMemo(
            () => FilterThreads(threads, activeFilter, activeSourceFilter, searchQuery),
            threads,
            activeFilter,
            activeSourceFilter?.ToString() ?? "",
            searchQuery);

        var effectiveSelectedId = selectedThreadId;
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
            if (!isWideLayout && !narrowSearchOpen)
            {
                setNarrowSearchOpen(true);
            }

            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                searchBoxRef.Current?.Focus(FocusState.Keyboard);
            });
        }

        void HandleSelectThread(string id)
        {
            setOpenedViaKeyboard(lastInputWasKeyboardRef.Current);
            setSelectedThreadId(id);
            if (!isWideLayout)
            {
                setNarrowShowDetail(true);
            }
        }

        void HandleFilterChanged(InboxFilter nextFilter) =>
            setActiveFilter(nextFilter);

        void HandleToggleMute(string id, bool isMuted) =>
            _ = RunMutationAsync(() => notificationService.SetMutedAsync(id, isMuted));

        void FocusListRowById(string? targetId, FocusState focusState = FocusState.Programmatic)
        {
            var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                var lv = listViewRef.Current;
                if (lv is null) return;

                if (targetId is not null)
                {
                    for (var i = 0; i < lv.Items.Count; i++)
                    {
                        if (lv.ContainerFromIndex(i) is ListViewItem container &&
                            AutomationProperties.GetAutomationId(container) == $"ThreadItem_{targetId}")
                        {
                            lv.ScrollIntoView(lv.Items[i]);
                            container.Focus(focusState);
                            return;
                        }
                    }
                }

                lv.Focus(focusState);
            });
        }

        void HandleToggleArchive(string id, bool isArchived)
        {
            // Select the adjacent thread below (or above if last) like Outlook/Mail instead of jumping to index 0,
            // reverting selection if the underlying service call fails.
            var previousSelectedId = effectiveSelectedId;
            string? nextSelectionId = null;
            if (id == effectiveSelectedId && visibleThreads.Count > 1)
            {
                var currentIdx = -1;
                for (var i = 0; i < visibleThreads.Count; i++)
                {
                    if (visibleThreads[i].Id == id)
                    {
                        currentIdx = i;
                        break;
                    }
                }

                if (currentIdx >= 0)
                {
                    nextSelectionId = currentIdx + 1 < visibleThreads.Count
                        ? visibleThreads[currentIdx + 1].Id
                        : visibleThreads[currentIdx - 1].Id;
                    setSelectedThreadId(nextSelectionId);
                }
            }

            if (isArchived)
            {
                lastArchivedIdRef.Current = id;
            }

            _ = RunMutationAsync(async () =>
            {
                try
                {
                    await notificationService.SetArchivedAsync(id, isArchived);
                }
                catch
                {
                    setSelectedThreadId(previousSelectedId);
                    throw;
                }
            });

            if (!isWideLayout)
            {
                setNarrowShowDetail(false);
            }

            // Preserve keyboard focus smoothly when the archived thread's detail header unmounts.
            FocusListRowById(nextSelectionId);
        }

        void HandleUndoArchive(string undoId)
        {
            _ = RunMutationAsync(async () =>
            {
                await notificationService.SetArchivedAsync(undoId, false);
                if (lastArchivedIdRef.Current == undoId)
                {
                    lastArchivedIdRef.Current = null;
                }
                setSelectedThreadId(undoId);
                FocusListRowById(undoId);
            });
        }

        void HandleClearFilters()
        {
            setActiveFilter(InboxFilter.All);
            setActiveSourceFilter(null);
            setSearchQuery("");
        }

        void NavigateBackToList()
        {
            setNarrowShowDetail(false);
            FocusListRowById(
                effectiveSelectedId,
                lastInputWasKeyboardRef.Current ? FocusState.Keyboard : FocusState.Programmatic);
        }

        canNarrowBackRef.Current = !isWideLayout && narrowShowDetail;
        navigateBackActionRef.Current = NavigateBackToList;

        void CyclePaneFocus(bool reverse)
        {
            var targets = new List<Control>();
            if (searchBoxRef.Current is { } sb && (isWideLayout || narrowSearchOpen))
                targets.Add(sb);
            if (listViewRef.Current is { } lv && (isWideLayout || !narrowShowDetail))
                targets.Add(lv);
            if (detailFocusRef.Current is { } df && (isWideLayout || narrowShowDetail))
                targets.Add(df);

            if (targets.Count == 0) return;

            var xamlRoot = ReactorApp.PrimaryWindow?.NativeWindow.Content?.XamlRoot;
            var focused = xamlRoot is not null ? FocusManager.GetFocusedElement(xamlRoot) as DependencyObject : null;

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

            targets[nextIdx].Focus(FocusState.Keyboard);
        }

        // Responsive TitleBar search with Search UIA landmark (Ctrl+F / Ctrl+E routed once on root)
        var searchBox = (AutoSuggestBox(
                text: searchQuery,
                onTextChanged: setSearchQuery,
                onQuerySubmitted: setSearchQuery) with
            {
                PlaceholderText = "Search notifications\u2026",
                QueryIcon = SymbolIcon("Find"),
            })
            .VAlign(VerticalAlignment.Center)
            .Landmark(AutomationLandmarkType.Search)
            .Set(asb =>
            {
                searchBoxRef.Current = asb;
                AutomationProperties.SetAcceleratorKey(asb, "Ctrl+F");
            })
            .OnPreviewKeyDown((_, e) =>
            {
                if (e.Key == VirtualKey.Escape)
                {
                    if (!string.IsNullOrEmpty(searchQuery))
                    {
                        setSearchQuery("");
                        e.Handled = true;
                    }
                    else if (!isWideLayout && narrowSearchOpen)
                    {
                        setNarrowSearchOpen(false);
                        e.Handled = true;
                    }
                }
            })
            .AutomationId("SearchAutoSuggestBox")
            .AutomationName("Search notifications");

        var settingsMenu = MenuItems(
            ToggleMenuItem("Compact list density", isCompactDensity, UpdateCompactDensity));

        var settingsButton = Button(
                Icon(FontIcon(SourceVisuals.GlyphSettings, fontSize: 16)),
                onClick: null)
            .SubtleButton()
            .MinWidth(40)
            .MinHeight(32)
            .Padding(8, 5)
            .AccessKey("S")
            .WithFlyout(settingsMenu)
            .AutomationId("BtnSettings")
            .AutomationName("Settings")
            .ToolTip("Settings");

        // Always keep identical keyed children in RightHeader across breakpoint transitions so
        // Reactor never reconciles different flyout button shapes.
        var narrowSearchButton = Button(
                Icon(FontIcon(SourceVisuals.GlyphSearch, fontSize: 16)),
                () =>
                {
                    if (narrowSearchOpen)
                    {
                        setNarrowSearchOpen(false);
                    }
                    else
                    {
                        FocusSearchBox();
                    }
                })
            .SubtleButton()
            .MinWidth(40)
            .MinHeight(32)
            .Padding(8, 5)
            .IsVisible(!isWideLayout)
            .WithKey("hdr-search")
            .AutomationId("BtnToggleNarrowSearch")
            .AutomationName("Search")
            .ToolTip("Search notifications (Ctrl+F)");

        var keyedSettingsButton = settingsButton.WithKey("hdr-settings");

        // Explicit responsive search widths across desktop breakpoints without magic margins.
        var searchWidth = isUltrawideLayout ? 440 : isLargeLayout ? 380 : 280;
        Element titleBarSearchContent = isWideLayout
            ? searchBox
                .Width(searchWidth)
                .HAlign(HorizontalAlignment.Center)
            : Empty();

        var titleBarTheme = observedActualTheme switch
        {
            ElementTheme.Dark => WindowTitleBarTheme.Dark,
            ElementTheme.Light => WindowTitleBarTheme.Light,
            _ => WindowTitleBarTheme.UseDefaultAppMode,
        };

        void FixTitleBarRightInset(Microsoft.UI.Xaml.Controls.TitleBar tb)
        {
            if (VisualTreeHelper.GetChildrenCount(tb) == 0 ||
                VisualTreeHelper.GetChild(tb, 0) is not Grid layoutRoot ||
                layoutRoot.ColumnDefinitions.Count < 12)
            {
                return;
            }

            // Column 10 is TitleBarMinDragRegionWidth (48 DIP by default); tighten to 8 DIP so
            // RightHeader (Settings) sits cleanly beside the caption buttons while drag space
            // remains abundant on both sides of the centered search box.
            var minDragCol = layoutRoot.ColumnDefinitions[10];
            if (Math.Abs(minDragCol.Width.Value - 8.0) > 0.5 || !minDragCol.Width.IsAbsolute)
            {
                minDragCol.Width = new GridLength(8.0);
            }

            // Column 11 is RightPaddingColumn; ensure it uses DIP-scaled caption width rather
            // than an unscaled physical RightInset at >100% DPI.
            var win = currentWindowRef.Current ?? ReactorApp.PrimaryWindow;
            var rightInsetPx = win?.AppWindow?.TitleBar?.RightInset ?? 0;
            var scale = tb.XamlRoot?.RasterizationScale ?? 1.0;
            if (rightInsetPx > 0 && scale > 0)
            {
                var captionDip = rightInsetPx / scale;
                var rightPadCol = layoutRoot.ColumnDefinitions[11];
                if (Math.Abs(rightPadCol.Width.Value - captionDip) > 0.5 || !rightPadCol.Width.IsAbsolute)
                {
                    rightPadCol.Width = new GridLength(captionDip);
                }
            }
        }

        var titleBar = (TitleBar("Unified Inbox") with
        {
            Icon = ImageIcon(new Uri("ms-appx:///Assets/Square44x44Logo.targetsize-24_altform-unplated.png")),
            HeightOption = WindowTitleBarHeight.Tall,
            AutoRefreshDragRegions = true,
            IsBackButtonVisible = !isWideLayout && narrowShowDetail,
            IsBackButtonEnabled = !isWideLayout && narrowShowDetail,
            OnBackRequested = NavigateBackToList,
            Content = titleBarSearchContent,
            RightHeader = HStack(4, narrowSearchButton, keyedSettingsButton)
                .VAlign(VerticalAlignment.Center),
        })
            .PreferredTheme(titleBarTheme)
            .Set(tb =>
            {
                if (!tb.Resources.ContainsKey("right-inset-wired"))
                {
                    tb.Resources["right-inset-wired"] = true;
                    tb.Loaded += (_, _) => FixTitleBarRightInset(tb);
                    tb.SizeChanged += (_, _) => FixTitleBarRightInset(tb);
                    tb.LayoutUpdated += (_, _) => FixTitleBarRightInset(tb);
                }
                FixTitleBarRightInset(tb);
            });

        // Collapsible full-width search bar for narrow (<860px) windows
        Element narrowSearchStrip = !isWideLayout && narrowSearchOpen
            ? Border(searchBox.HAlign(HorizontalAlignment.Stretch))
                .Padding(16, 4, 16, 8)
            : Empty();

        var listWidth = isUltrawideLayout ? 440 : isLargeLayout ? 380 : 340;
        var detailPaneWidth = isWideLayout ? Math.Max(320, windowWidth - listWidth) : windowWidth;

        var listPane = Component<NotificationListPane, NotificationListPaneProps>(
            new NotificationListPaneProps(
                VisibleThreads: visibleThreads,
                SelectedThreadId: effectiveSelectedId,
                ActiveFilter: activeFilter,
                ActiveSourceFilter: activeSourceFilter,
                SearchQuery: searchQuery,
                IsLoading: isLoading,
                IsRefreshing: isRefreshing,
                IsNarrowLayout: !isWideLayout,
                IsNarrowSearchOpen: narrowSearchOpen,
                IsCompactDensity: isCompactDensity,
                ErrorMessage: errorMessage,
                Now: clockTick,
                ListViewRef: listViewRef,
                OnSelectThread: HandleSelectThread,
                OnFilterChanged: HandleFilterChanged,
                OnSourceFilterChanged: setActiveSourceFilter,
                OnRefresh: () => _ = LoadThreadsAsync(showInitialSpinner: false, showRefreshSpinner: true),
                OnClearFilters: HandleClearFilters,
                OnToggleMute: HandleToggleMute,
                OnToggleArchive: HandleToggleArchive));

        // In narrow single-pane mode, put the list on LayerFill matching the detail view.
        var listSurface = (isWideLayout
            ? Border(listPane)
            : Border(listPane)
                .Background(Theme.LayerFill)
                .BorderBrush(Theme.CardStroke)
                .BorderThickness(0, 1, 0, 0))
            .Landmark(AutomationLandmarkType.Custom)
            .Set(el => AutomationProperties.SetLocalizedLandmarkType(el, "Notifications"))
            .AutomationName("Notifications list");

        var detailPane = Component<NotificationDetailPane, NotificationDetailPaneProps>(
            new NotificationDetailPaneProps(
                Thread: selectedThread,
                InitialSourceFilter: activeSourceFilter,
                IsLoading: isLoading,
                IsNarrowLayout: !isWideLayout,
                DetailPaneWidth: detailPaneWidth,
                TextScaleFactor: textScaleFactor,
                OpenedViaKeyboard: openedViaKeyboard,
                HasAnyVisibleThreads: visibleThreads.Count > 0,
                SortOrder: sortOrder,
                Now: clockTick,
                DetailFocusRef: detailFocusRef,
                OnSortOrderChanged: UpdateSortOrder,
                OnToggleMute: HandleToggleMute,
                OnToggleArchive: HandleToggleArchive))
            .WithKey(selectedThread?.Id ?? (isLoading ? "loading" : "empty"));

        var detailSurface = Border(detailPane)
            .Background(Theme.LayerFill)
            .BorderBrush(Theme.CardStroke)
            .BorderThickness(isWideLayout ? new Thickness(1, 1, 0, 0) : new Thickness(0, 1, 0, 0))
            .CornerRadius(isWideLayout
                ? new CornerRadius(SourceVisuals.OverlayCornerRadius.TopLeft, 0, 0, 0)
                : new CornerRadius(0))
            .Landmark(AutomationLandmarkType.Main)
            .AutomationName("Notification details");

        Element mainWorkspace;
        if (isWideLayout)
        {
            mainWorkspace = Grid(
                columns: [GridSize.Px(listWidth), GridSize.Star(1)],
                rows: [GridSize.Star(1)],
                listSurface.Grid(0, 0),
                detailSurface.Grid(0, 1));
        }
        else if (narrowShowDetail && selectedThread is not null)
        {
            mainWorkspace = detailSurface;
        }
        else
        {
            mainWorkspace = listSurface;
        }

        // Root grid with global keyboard navigation:
        // - Ctrl+F / Ctrl+E: open & focus search (works in both wide and narrow layouts)
        // - F5: refresh notifications from any pane
        // - F6 / Shift+F6: cycle keyboard focus between TitleBar search, List, and Detail panes
        // - Alt+Left, Escape (outside TextBox), mouse XButton1: Back in narrow detail view
        var root = Grid(
            columns: [GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Star(1)],
            titleBar.Grid(0, 0),
            narrowSearchStrip.Grid(1, 0),
            mainWorkspace.Grid(2, 0))
            .Set(g =>
            {
                if (!g.Resources.ContainsKey("win-size-wired"))
                {
                    g.Resources["win-size-wired"] = true;
                    g.Loaded += (_, _) => SyncMicaAndCaptionToActualTheme(g);
                    g.ActualThemeChanged += (sender, _) => SyncMicaAndCaptionToActualTheme(sender);
                    g.AddHandler(
                        UIElement.PointerPressedEvent,
                        new PointerEventHandler((_, e) =>
                        {
                            lastInputWasKeyboardRef.Current = false;
                            if (canNarrowBackRef.Current &&
                                e.GetCurrentPoint(null).Properties.PointerUpdateKind == PointerUpdateKind.XButton1Pressed)
                            {
                                navigateBackActionRef.Current();
                                e.Handled = true;
                            }
                        }),
                        handledEventsToo: true);
                    g.SizeChanged += (_, args) =>
                    {
                        var w = Math.Round(args.NewSize.Width);
                        if (w > 0 && Math.Abs(w - windowWidthRef.Current) >= 8)
                        {
                            windowWidthRef.Current = w;
                            setWindowWidth(w);
                        }
                    };
                }
            })
            .OnPreviewKeyDown((_, e) =>
            {
                lastInputWasKeyboardRef.Current = true;
                var ctrlDown = InputKeyboardSource
                    .GetKeyStateForCurrentThread(VirtualKey.Control)
                    .HasFlag(CoreVirtualKeyStates.Down);
                var shiftDown = InputKeyboardSource
                    .GetKeyStateForCurrentThread(VirtualKey.Shift)
                    .HasFlag(CoreVirtualKeyStates.Down);
                var altDown = InputKeyboardSource
                    .GetKeyStateForCurrentThread(VirtualKey.Menu)
                    .HasFlag(CoreVirtualKeyStates.Down);

                if (ctrlDown && !altDown && (e.Key == VirtualKey.F || e.Key == VirtualKey.E))
                {
                    FocusSearchBox();
                    e.Handled = true;
                    return;
                }

                if (e.Key == VirtualKey.F5 && !ctrlDown && !altDown)
                {
                    _ = LoadThreadsAsync(showInitialSpinner: false, showRefreshSpinner: true);
                    e.Handled = true;
                    return;
                }

                if (ctrlDown && !altDown && !shiftDown && e.Key == VirtualKey.Z && lastArchivedIdRef.Current is { } undoId)
                {
                    var focusedForUndo = ReactorApp.PrimaryWindow?.NativeWindow.Content?.XamlRoot is { } undoRoot
                        ? FocusManager.GetFocusedElement(undoRoot)
                        : null;
                    if (focusedForUndo is not Microsoft.UI.Xaml.Controls.TextBox and not Microsoft.UI.Xaml.Controls.AutoSuggestBox)
                    {
                        HandleUndoArchive(undoId);
                        e.Handled = true;
                        return;
                    }
                }

                if (e.Key == VirtualKey.Delete && !ctrlDown && !altDown && !shiftDown &&
                    selectedThread is { IsArchived: false } activeThread)
                {
                    var focusedForDelete = ReactorApp.PrimaryWindow?.NativeWindow.Content?.XamlRoot is { } delRoot
                        ? FocusManager.GetFocusedElement(delRoot)
                        : null;
                    if (ReferenceEquals(focusedForDelete, detailFocusRef.Current))
                    {
                        HandleToggleArchive(activeThread.Id, true);
                        e.Handled = true;
                        return;
                    }
                }

                if (e.Key == VirtualKey.F6 && !ctrlDown && !altDown)
                {
                    CyclePaneFocus(reverse: shiftDown);
                    e.Handled = true;
                    return;
                }

                if (!isWideLayout && narrowShowDetail)
                {
                    if (altDown && e.Key == VirtualKey.Left)
                    {
                        NavigateBackToList();
                        e.Handled = true;
                    }
                    else if (e.Key == VirtualKey.Escape)
                    {
                        var focused = ReactorApp.PrimaryWindow?.NativeWindow.Content?.XamlRoot is { } xamlRoot
                            ? FocusManager.GetFocusedElement(xamlRoot)
                            : null;
                        if (focused is not Microsoft.UI.Xaml.Controls.TextBox and not Microsoft.UI.Xaml.Controls.AutoSuggestBox)
                        {
                            NavigateBackToList();
                            e.Handled = true;
                        }
                    }
                }
            });

        return root;
    }

    private static bool IsDescendantOrSelf(DependencyObject candidate, DependencyObject ancestor)
    {
        for (var current = candidate; current is not null; current = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }
        return false;
    }

    private static IReadOnlyList<NotificationThread> FilterThreads(
        IReadOnlyList<NotificationThread> threads,
        InboxFilter filter,
        NotificationSource? sourceFilter,
        string searchQuery)
    {
        IEnumerable<NotificationThread> query = filter switch
        {
            InboxFilter.Archived => threads.Where(t => t.IsArchived),
            _ => threads.Where(t => !t.IsArchived),
        };

        if (sourceFilter is { } src)
        {
            query = query.Where(t => t.Sources.Contains(src));
        }

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var term = searchQuery.Trim();
            query = query.Where(t =>
                t.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                t.SummaryPreview.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                t.Activities.Any(a =>
                    a.Body.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    a.Headline.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    a.Actor.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    a.Actor.Handle.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        return query.ToList();
    }
}
