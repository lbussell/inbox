using Inbox.Models;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI;

internal sealed record NotificationListPaneProps(
    IReadOnlyList<NotificationThread> VisibleThreads,
    string? SelectedThreadId,
    InboxFilter ActiveFilter,
    NotificationSource? ActiveSourceFilter,
    string SearchQuery,
    bool IsLoading,
    bool IsRefreshing,
    bool IsNarrowLayout,
    bool IsNarrowSearchOpen,
    bool IsCompactDensity,
    string? ErrorMessage,
    DateTimeOffset Now,
    Ref<ListView?> ListViewRef,
    Action<string> OnSelectThread,
    Action<InboxFilter> OnFilterChanged,
    Action<NotificationSource?> OnSourceFilterChanged,
    Action OnRefresh,
    Action OnClearFilters,
    Action<string, bool> OnToggleMute,
    Action<string, bool> OnToggleArchive);

internal sealed class NotificationListPane : Component<NotificationListPaneProps>
{
    private const string ThreadIdPrefix = "ThreadItem_";
    private static Style? s_wideItemStyle;
    private static Style? s_narrowItemStyle;

    private sealed class ListContextState
    {
        public IReadOnlyList<NotificationThread> Threads = Array.Empty<NotificationThread>();
        public DateTimeOffset Now = DateTimeOffset.Now;
        public Action<string, bool> OnToggleMute = (_, _) => { };
        public Action<string, bool> OnToggleArchive = (_, _) => { };
    }

    private static Style GetItemContainerStyle(bool isNarrow)
    {
        var cached = isNarrow ? s_narrowItemStyle : s_wideItemStyle;
        if (cached is not null)
        {
            return cached;
        }

        var style = new Style(typeof(ListViewItem));
        if (Application.Current?.Resources.TryGetValue("DefaultListViewItemStyle", out var baseRes) == true &&
            baseRes is Style baseStyle)
        {
            style.BasedOn = baseStyle;
        }

        // Wide mode (SelectionMode.Single): 20 DIP left padding inside the 4px ListView gutter places row
        // text at 24 DIP (13 DIP clear of the 3px selection indicator bar) aligned with the wide tabs.
        // Narrow mode (SelectionMode.None, no indicator bar): 12 DIP inside 4px = 16 DIP matching narrow detail & search.
        var leftPad = isNarrow ? 12 : 20;
        var rightPad = isNarrow ? 12 : 14;
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(leftPad, 0, rightPad, 0)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 1)));
        style.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));

        if (isNarrow) s_narrowItemStyle = style;
        else s_wideItemStyle = style;
        return style;
    }

    private static string BuildAccessibleName(NotificationThread thread, DateTimeOffset now)
    {
        var accessibleTime = SourceVisuals.FormatRelativeAccessible(thread.LastActivityAt, now);
        var mutedDesc = thread.IsMuted ? ", muted" : "";
        return $"{thread.Title}, {accessibleTime}{mutedDesc}. {thread.SummaryPreview}";
    }

    private static void ApplyContainerMetadata(ListViewItem lvi, NotificationThread thread, DateTimeOffset now)
    {
        AutomationProperties.SetAutomationId(lvi, $"{ThreadIdPrefix}{thread.Id}");
        AutomationProperties.SetName(lvi, BuildAccessibleName(thread, now));
    }

    private static Microsoft.UI.Xaml.Controls.FontIcon CreateMenuFontIcon(string glyph)
    {
        var icon = new Microsoft.UI.Xaml.Controls.FontIcon
        {
            Glyph = glyph,
            FontSize = 16,
        };
        if (Application.Current?.Resources.TryGetValue("SymbolThemeFontFamily", out var res) == true &&
            res is FontFamily ff)
        {
            icon.FontFamily = ff;
        }
        return icon;
    }

    /// <summary>
    /// Wires container-level UIA metadata and dynamic ContextRequested menus onto realized
    /// ListViewItems. Reactor's ListViewHandler binds integer indices (0..N), so lookups use
    /// args.ItemIndex / IndexFromContainer rather than args.Item.
    /// </summary>
    private static void AttachContainerAccessibility(ListView lv, ListContextState state)
    {
        var alreadyWired = lv.Tag is ListContextState;
        lv.Tag = state;

        // Keep already-realized containers' UIA names & IDs in sync on in-place state updates (e.g. Mute).
        for (var i = 0; i < state.Threads.Count; i++)
        {
            if (lv.ContainerFromIndex(i) is ListViewItem realized)
            {
                ApplyContainerMetadata(realized, state.Threads[i], state.Now);
            }
        }

        if (alreadyWired)
        {
            return;
        }

        lv.ContainerContentChanging += (sender, args) =>
        {
            if (args.ItemContainer is not ListViewItem lvi ||
                sender is not ListView list ||
                list.Tag is not ListContextState liveState)
            {
                return;
            }

            var idx = args.ItemIndex;
            if (idx >= 0 && idx < liveState.Threads.Count)
            {
                ApplyContainerMetadata(lvi, liveState.Threads[idx], liveState.Now);
            }

            if (lvi.Tag is not string lviTag || lviTag != "ctx-wired")
            {
                lvi.Tag = "ctx-wired";
                lvi.ContextRequested += (itemSender, ctxArgs) =>
                {
                    if (itemSender is not ListViewItem container ||
                        sender is not ListView ownerList ||
                        ownerList.Tag is not ListContextState currentState)
                    {
                        return;
                    }

                    var itemIdx = ownerList.IndexFromContainer(container);
                    if (itemIdx < 0 || itemIdx >= currentState.Threads.Count) return;
                    var thread = currentState.Threads[itemIdx];

                    var flyout = new MenuFlyout();

                    var muteItem = new MenuFlyoutItem
                    {
                        Text = thread.IsMuted ? "Unmute notifications" : "Mute notifications",
                        Icon = CreateMenuFontIcon(thread.IsMuted ? SourceVisuals.GlyphUnmute : SourceVisuals.GlyphMute),
                    };
                    muteItem.Click += (_, _) => currentState.OnToggleMute(thread.Id, !thread.IsMuted);

                    var copyItem = new MenuFlyoutItem
                    {
                        Text = "Copy title",
                        Icon = CreateMenuFontIcon(SourceVisuals.GlyphCopy),
                    };
                    copyItem.Click += (_, _) =>
                    {
                        var pkg = new DataPackage();
                        pkg.SetText(thread.Title);
                        Clipboard.SetContent(pkg);
                    };

                    var archiveItem = new MenuFlyoutItem
                    {
                        Text = thread.IsArchived ? "Restore to Inbox" : "Archive",
                        Icon = CreateMenuFontIcon(thread.IsArchived ? SourceVisuals.GlyphRestore : SourceVisuals.GlyphArchive),
                    };
                    if (!thread.IsArchived)
                    {
                        archiveItem.KeyboardAcceleratorTextOverride = "Delete";
                    }
                    archiveItem.Click += (_, _) => currentState.OnToggleArchive(thread.Id, !thread.IsArchived);

                    flyout.Items.Add(muteItem);
                    flyout.Items.Add(copyItem);
                    flyout.Items.Add(new MenuFlyoutSeparator());
                    flyout.Items.Add(archiveItem);

                    if (ctxArgs.TryGetPosition(container, out var point))
                    {
                        flyout.ShowAt(container, point);
                    }
                    else
                    {
                        flyout.ShowAt(container);
                    }
                    ctxArgs.Handled = true;
                };
            }
        };
    }

    private static T? FindAncestor<T>(DependencyObject? start) where T : DependencyObject
    {
        for (var current = start; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is T match)
            {
                return match;
            }
        }
        return null;
    }

    public override Element Render()
    {
        var p = Props;
        var now = p.Now;
        var minuteBucket = now.ToUnixTimeSeconds() / 60;
        var contextStateRef = UseRef(new ListContextState());
        contextStateRef.Current.Threads = p.VisibleThreads;
        contextStateRef.Current.Now = now;
        contextStateRef.Current.OnToggleMute = p.OnToggleMute;
        contextStateRef.Current.OnToggleArchive = p.OnToggleArchive;

        // Memoize row elements so unrelated selection renders preserve the exact Element[]
        // reference and ListView never recycles containers or drops scroll/focus position.
        var trimmedQuery = p.SearchQuery.Trim();
        var memoizedItems = UseMemo(
            () => p.VisibleThreads
                .Select(thread => BuildThreadRow(thread, now, p.IsCompactDensity, trimmedQuery))
                .ToArray(),
            p.VisibleThreads,
            p.IsCompactDensity,
            trimmedQuery,
            minuteBucket);

        var filterSelector = SelectorBar(
            [
                SelectorBarItem("Inbox"),
                SelectorBarItem("Archived"),
            ],
            selectedIndex: (int)p.ActiveFilter,
            onSelectedIndexChanged: idx =>
            {
                if (idx >= 0 && idx <= (int)InboxFilter.Archived)
                {
                    p.OnFilterChanged((InboxFilter)idx);
                }
            })
            .VAlign(VerticalAlignment.Center)
            .Margin(p.IsNarrowLayout ? 4 : 12, 0, 12, 0)
            .Set(sb => SourceVisuals.NameSelectorBarInnerList(sb, "Mailbox views"))
            .AutomationId("InboxFilterBar");

        var sourceMenuItems = new List<Microsoft.UI.Reactor.Core.MenuFlyoutItemBase>
        {
            RadioMenuItem(
                "All sources",
                "SourceFilter",
                p.ActiveSourceFilter is null,
                () => p.OnSourceFilterChanged(null)),
            MenuSeparator(),
        };

        foreach (var source in SourceVisuals.OrderSources(Enum.GetValues<NotificationSource>()))
        {
            var captured = source;
            sourceMenuItems.Add(RadioMenuItem(
                SourceVisuals.GetDisplayName(captured),
                "SourceFilter",
                p.ActiveSourceFilter == captured,
                () => p.OnSourceFilterChanged(captured)));
        }

        var isSourceFiltered = p.ActiveSourceFilter is not null;
        var filterButtonLabel = p.ActiveSourceFilter is { } activeSource
            ? SourceVisuals.GetDisplayName(activeSource)
            : "All sources";

        var sourceFilterButton = DropDownButton(filterButtonLabel, MenuItems(sourceMenuItems.ToArray()))
            .VAlign(VerticalAlignment.Center)
            .HAlign(HorizontalAlignment.Left)
            .AccessKey("F")
            .AutomationId("BtnSourceFilter")
            .AutomationName($"{filterButtonLabel}, filter notifications by source")
            .ToolTip("Filter notifications by source");

        Element sourceFilterCluster = isSourceFiltered
            ? HStack(4,
                sourceFilterButton,
                Button(
                        Icon(FontIcon(SourceVisuals.GlyphDismiss, fontSize: 12)),
                        () => p.OnSourceFilterChanged(null))
                    .SubtleButton()
                    .MinWidth(32)
                    .MinHeight(32)
                    .Padding(6, 5)
                    .VAlign(VerticalAlignment.Center)
                    .AutomationId("BtnClearSourceFilter")
                    .AutomationName("Clear source filter")
                    .ToolTip("Clear source filter"))
                .VAlign(VerticalAlignment.Center)
            : sourceFilterButton;

        // Keep Refresh enabled while running so keyboard focus never jumps off the button; ignore re-entrant clicks.
        var refreshButton = Button(
                p.IsRefreshing
                    ? ProgressRing()
                        .Size(16, 16)
                        .AutomationName("Refreshing notifications")
                    : Icon(FontIcon(SourceVisuals.GlyphRefresh, fontSize: 16)),
                () => { if (!p.IsRefreshing) p.OnRefresh(); })
            .SubtleButton()
            .MinWidth(40)
            .MinHeight(32)
            .Padding(8, 5)
            .VAlign(VerticalAlignment.Center)
            .AccessKey("R")
            .Set(btn => AutomationProperties.SetAcceleratorKey(btn, "F5"))
            .AutomationId("BtnRefreshList")
            .AutomationName("Refresh notifications")
            .ToolTip("Refresh (F5)");

        // Narrow mode combines tabs + Source + Refresh onto one compact 52 DIP row to maximize list space.
        // Wide mode uses 53 + 48 = 101 DIP matching detailSurface's 1px top border + 52 + 48 = 101 DIP (0px divider step).
        Element headerRow0;
        Element headerRow1;
        if (p.IsNarrowLayout)
        {
            headerRow0 = Border(
                Grid(
                    columns: [GridSize.Star(1), GridSize.Auto],
                    rows: [GridSize.Star(1)],
                    filterSelector.Grid(0, 0),
                    HStack(4, sourceFilterCluster, refreshButton)
                        .VAlign(VerticalAlignment.Center)
                        .Margin(0, 0, 16, 0)
                        .Grid(0, 1)))
                .MinHeight(52);
            headerRow1 = Empty();
        }
        else
        {
            headerRow0 = Border(filterSelector)
                .MinHeight(53);

            headerRow1 = Border(
                Grid(
                    columns: [GridSize.Star(1), GridSize.Auto],
                    rows: [GridSize.Star(1)],
                    sourceFilterCluster.Grid(0, 0),
                    refreshButton.Grid(0, 1)))
                .MinHeight(48)
                .Padding(24, 0, 6, 0);
        }

        // Only show the collapsed search pill in narrow mode when the search strip is hidden.
        Element activeFilterStrip = Empty();
        var showNarrowSearchPill = p.IsNarrowLayout && !p.IsNarrowSearchOpen && !string.IsNullOrWhiteSpace(p.SearchQuery);
        if (showNarrowSearchPill)
        {
            activeFilterStrip = Border(
                Grid(
                    columns: [GridSize.Star(1), GridSize.Auto],
                    rows: [GridSize.Auto],
                    SourceVisuals.Caption($"Search: \"{p.SearchQuery.Trim()}\"")
                        .TextTrimming(TextTrimming.CharacterEllipsis)
                        .VAlign(VerticalAlignment.Center)
                        .Margin(0, 0, 8, 0)
                        .Grid(0, 0),
                    Button("Clear", p.OnClearFilters)
                        .SubtleButton()
                        .MinHeight(32)
                        .Padding(10, 4)
                        .AutomationId("BtnClearActiveFilters")
                        .AutomationName("Clear active search")
                        .Grid(0, 1)))
                .Background(Theme.SubtleFill)
                .WithBorder(SourceVisuals.ChipBorder, 1)
                .CornerRadius(SourceVisuals.ControlCornerRadius)
                .Padding(12, 2, 4, 2)
                .Margin(16, 0, 16, 8);
        }

        var divider = Border(Empty())
            .Height(1)
            .Background(Theme.DividerStroke);

        Element listArea;
        if (p.IsLoading)
        {
            listArea = Border(
                VStack(12,
                    ProgressRing()
                        .Size(32, 32)
                        .HAlign(HorizontalAlignment.Center)
                        .AutomationId("LoadingRing"),
                    SourceVisuals.Body("Loading unified notifications\u2026")
                        .Foreground(Theme.SecondaryText)
                        .HAlign(HorizontalAlignment.Center)
                ).Center());
        }
        else if (!string.IsNullOrWhiteSpace(p.ErrorMessage))
        {
            listArea = Border(
                VStack(12,
                    InfoBar("Couldn't load notifications", p.ErrorMessage) with
                    {
                        Severity = InfoBarSeverity.Error,
                        IsOpen = true,
                        IsClosable = false,
                        ActionButtonContent = "Retry",
                        OnActionButtonClick = p.OnRefresh,
                    }
                ).Padding(16));
        }
        else if (p.VisibleThreads.Count == 0)
        {
            var (emptyGlyph, emptyTitle, emptyBody, clearButtonLabel) = GetEmptyStateCopy(p);
            var offerSearchArchived = !string.IsNullOrWhiteSpace(p.SearchQuery) && p.ActiveFilter == InboxFilter.All;
            var emptyButtons = new List<Element>();
            if (clearButtonLabel is not null)
            {
                emptyButtons.Add(
                    Button(clearButtonLabel, p.OnClearFilters)
                        .AccentButton()
                        .AutomationId("BtnEmptyResetFilters")
                        .AutomationName(clearButtonLabel));
            }
            if (offerSearchArchived)
            {
                emptyButtons.Add(
                    Button("Search in Archived", () => p.OnFilterChanged(InboxFilter.Archived))
                        .AutomationId("BtnSearchArchived")
                        .AutomationName("Search in Archived"));
            }

            listArea = Border(
                VStack(10,
                    SourceVisuals.Glyph(emptyGlyph, 32, Theme.SecondaryText)
                        .HAlign(HorizontalAlignment.Center),
                    SourceVisuals.BodyStrong(emptyTitle)
                        .HAlign(HorizontalAlignment.Center),
                    SourceVisuals.Caption(emptyBody)
                        .TextWrapping(TextWrapping.Wrap)
                        .TextAlignment(TextAlignment.Center)
                        .MaxWidth(260)
                        .HAlign(HorizontalAlignment.Center),
                    emptyButtons.Count > 0
                        ? HStack(8, emptyButtons.ToArray())
                            .Margin(0, 6, 0, 0)
                            .HAlign(HorizontalAlignment.Center)
                        : Empty()
                ).Center().Padding(24));
        }
        else
        {
            var threads = p.VisibleThreads;

            void HandleActivation(int idx)
            {
                if (idx >= 0 && idx < threads.Count)
                {
                    p.OnSelectThread(threads[idx].Id);
                }
            }

            ListViewElement lv;
            if (p.IsNarrowLayout)
            {
                lv = ListView(memoizedItems) with
                {
                    SelectionMode = ListViewSelectionMode.None,
                    OnItemClick = HandleActivation,
                };
            }
            else
            {
                var selectedIdx = -1;
                for (var i = 0; i < threads.Count; i++)
                {
                    if (threads[i].Id == p.SelectedThreadId)
                    {
                        selectedIdx = i;
                        break;
                    }
                }

                lv = ListView(
                    selectedIndex: selectedIdx,
                    onSelectedIndexChanged: HandleActivation,
                    items: memoizedItems)
                    .SelectionMode(ListViewSelectionMode.Single);
            }

            listArea = lv
                .ItemContainerStyle(GetItemContainerStyle(p.IsNarrowLayout))
                .Padding(4, 4, 4, 8)
                .Set(nativeLv =>
                {
                    p.ListViewRef.Current = nativeLv;
                    AttachContainerAccessibility(nativeLv, contextStateRef.Current);
                })
                .OnPreviewKeyDown((sender, e) =>
                {
                    if (e.Key != VirtualKey.Delete || sender is not ListView nativeLv)
                    {
                        return;
                    }

                    // Resolve the actually focused ListViewItem first so Delete works accurately in
                    // narrow mode (where SelectionMode is None) as well as wide mode.
                    NotificationThread? target = null;
                    if (nativeLv.XamlRoot is { } xamlRoot &&
                        FocusManager.GetFocusedElement(xamlRoot) is DependencyObject focused)
                    {
                        var focusedContainer = FindAncestor<ListViewItem>(focused);
                        if (focusedContainer is not null)
                        {
                            var idx = nativeLv.IndexFromContainer(focusedContainer);
                            if (idx >= 0 && idx < threads.Count)
                            {
                                target = threads[idx];
                            }
                        }
                    }

                    if (target is null && !p.IsNarrowLayout && p.SelectedThreadId is { } selectedId)
                    {
                        target = threads.FirstOrDefault(t => t.Id == selectedId);
                    }

                    if (target is not null && !target.IsArchived)
                    {
                        p.OnToggleArchive(target.Id, true);
                        e.Handled = true;
                    }
                })
                .AutomationId("NotificationListView")
                .AutomationName("Unified notifications list");
        }

        return Grid(
            columns: [GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Auto, GridSize.Auto, GridSize.Star(1)],
            headerRow0.Grid(0, 0),
            headerRow1.Grid(1, 0),
            activeFilterStrip.Grid(2, 0),
            divider.Grid(3, 0),
            listArea.Grid(4, 0));
    }

    private static (string Glyph, string Title, string Body, string? ClearLabel) GetEmptyStateCopy(
        NotificationListPaneProps p)
    {
        var hasSearch = !string.IsNullOrWhiteSpace(p.SearchQuery);
        var hasSource = p.ActiveSourceFilter is not null;

        if (hasSearch && hasSource)
        {
            return (
                SourceVisuals.GlyphSearch,
                "No matching notifications",
                $"No {SourceVisuals.GetDisplayName(p.ActiveSourceFilter!.Value)} notifications match \u201C{p.SearchQuery.Trim()}\u201D.",
                "Clear filters");
        }

        if (hasSearch)
        {
            return (
                SourceVisuals.GlyphSearch,
                "No matching notifications",
                $"No notifications match \u201C{p.SearchQuery.Trim()}\u201D. Try a different search term.",
                "Clear search");
        }

        if (hasSource)
        {
            return (
                SourceVisuals.GlyphFilter,
                $"No {SourceVisuals.GetDisplayName(p.ActiveSourceFilter!.Value)} notifications",
                "Clear the source filter to see notifications from all sources.",
                "Clear source filter");
        }

        return p.ActiveFilter switch
        {
            InboxFilter.Archived => (
                SourceVisuals.GlyphArchive,
                "Archive is empty",
                "Archived notification threads will appear here.",
                "Go to Inbox"),
            _ => (
                SourceVisuals.GlyphInbox,
                "Your inbox is empty",
                "Unified notifications from GitHub, Teams, Email, Calendar, and SharePoint will show up here.",
                null),
        };
    }

    private static string ResolvePreviewText(NotificationThread thread, string searchTerm)
    {
        if (string.IsNullOrEmpty(searchTerm) ||
            thread.Title.Contains(searchTerm, StringComparison.OrdinalIgnoreCase) ||
            thread.SummaryPreview.Contains(searchTerm, StringComparison.OrdinalIgnoreCase))
        {
            return thread.SummaryPreview;
        }

        var match = thread.Activities
            .OrderByDescending(a => a.Timestamp)
            .FirstOrDefault(a =>
                a.Body.Contains(searchTerm, StringComparison.OrdinalIgnoreCase) ||
                a.Headline.Contains(searchTerm, StringComparison.OrdinalIgnoreCase) ||
                a.Actor.DisplayName.Contains(searchTerm, StringComparison.OrdinalIgnoreCase) ||
                a.Actor.Handle.Contains(searchTerm, StringComparison.OrdinalIgnoreCase));

        return match is not null
            ? $"{match.Actor.DisplayName}: {match.Body}"
            : thread.SummaryPreview;
    }

    private static Element BuildThreadRow(
        NotificationThread thread,
        DateTimeOffset now,
        bool compact,
        string searchTerm)
    {
        var relativeTime = SourceVisuals.FormatRelativeShort(thread.LastActivityAt, now);

        var rightMetaElements = new List<Element>();

        if (thread.IsMuted)
        {
            rightMetaElements.Add(
                SourceVisuals.Glyph(SourceVisuals.GlyphMute, 12, Theme.SecondaryText)
                    .VAlign(VerticalAlignment.Center)
                    .ToolTip("Muted"));
        }

        rightMetaElements.Add(
            SourceVisuals.Caption(relativeTime)
                .VAlign(VerticalAlignment.Center));

        var titleBlock = SourceVisuals.Body(thread.Title)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(1)
            .Margin(0, 0, 10, 0)
            .Set(SourceVisuals.AttachTrimmedToolTip);

        var topRow = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            titleBlock.Grid(0, 0),
            HStack(6, rightMetaElements.ToArray())
                .VAlign(VerticalAlignment.Center)
                .Grid(0, 1));

        var previewBlock = SourceVisuals.Caption(ResolvePreviewText(thread, searchTerm))
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(1);

        // No AutomationName on the inner Border so UIA exposes only the ListViewItem (no duplicate Group).
        return Border(
            VStack(compact ? 1 : 4,
                topRow,
                previewBlock))
            .Padding(0, compact ? 5 : 10, 0, compact ? 5 : 10)
            .WithKey(thread.Id);
    }
}
