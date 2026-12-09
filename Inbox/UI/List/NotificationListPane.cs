using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal sealed record NotificationListPaneProps(
    IReadOnlyList<NotificationThread> VisibleThreads,
    string? SelectedThreadId,
    InboxFilter ActiveFilter,
    NotificationSource? ActiveSourceFilter,
    string SearchQuery,
    bool IsLoading,
    bool IsReloading,
    string? LoadError,
    string? MutationError,
    Action OnDismissMutationError,
    bool IsNarrowLayout,
    bool IsNarrowSearchOpen,
    bool IsCompactDensity,
    DateTimeOffset Now,
    ElementRef<ListView> ListRef,
    Command RefreshCommand,
    InboxActions Actions);

internal sealed class NotificationListPane : Component<NotificationListPaneProps>
{
    private static readonly NotificationSource[] s_allSources =
    [
        NotificationSource.GitHub,
        NotificationSource.Teams,
        NotificationSource.Email,
        NotificationSource.Calendar,
        NotificationSource.SharePoint,
    ];

    public override Element Render()
    {
        var p = Props;
        var trimmedQuery = p.SearchQuery.Trim();

        var filterBar = SelectorBar(
                items:
                [
                    SelectorBarItem("Inbox"),
                    SelectorBarItem("Archived"),
                ],
                selectedIndex: (int)p.ActiveFilter,
                onSelectedIndexChanged: idx =>
                {
                    if (idx >= 0 && idx <= 1)
                    {
                        p.Actions.SetFilter((InboxFilter)idx);
                    }
                })
            .HAlign(HorizontalAlignment.Left)
            .Margin(-12, 0, 0, 0)
            .AutomationId("InboxFilterSelectorBar")
            .AutomationName("Mailbox views");

        var sourceMenuItems = new List<Microsoft.UI.Reactor.Core.MenuFlyoutItemBase>
        {
            RadioMenuItem(
                "All sources",
                "ListSourceFilter",
                p.ActiveSourceFilter is null,
                () => p.Actions.SetSourceFilter(null)),
            MenuSeparator(),
        };

        foreach (var src in s_allSources)
        {
            var captured = src;
            sourceMenuItems.Add(
                RadioMenuItem(
                    InboxTheme.GetDisplayName(captured),
                    "ListSourceFilter",
                    p.ActiveSourceFilter == captured,
                    () => p.Actions.SetSourceFilter(captured)) with
                {
                    IconElement = FontIcon(InboxTheme.GetGlyph(captured), fontSize: 16),
                });
        }

        var sourceLabel = p.ActiveSourceFilter is { } activeSrc
            ? InboxTheme.GetDisplayName(activeSrc)
            : "All sources";

        var sourceFilterBtn = DropDownButton(sourceLabel, MenuItems(sourceMenuItems.ToArray()))
            .MinHeight(32)
            .AutomationId("BtnSourceFilter")
            .AutomationName($"{sourceLabel}, filter notifications by source");

        Element sourceFilterCluster = p.ActiveSourceFilter is { } filteredSrc
            ? HStack(4,
                sourceFilterBtn,
                Button(
                        Icon(FontIcon(Glyphs.Dismiss, fontSize: 12)),
                        () => p.Actions.SetSourceFilter(null))
                    .SubtleButton()
                    .MinWidth(32)
                    .MinHeight(32)
                    .Padding(6, 4)
                    .AutomationId("BtnClearSourceFilter")
                    .AutomationName($"Clear {InboxTheme.GetDisplayName(filteredSrc)} filter")
                    .ToolTip($"Clear {InboxTheme.GetDisplayName(filteredSrc)} filter"))
            : sourceFilterBtn;

        // Keep the Button mounted and disabled while reloading so keyboard focus never drops.
        var refreshControl = Button(
                p.IsReloading
                    ? ProgressRing().Size(16, 16)
                    : Icon(FontIcon(Glyphs.Refresh, fontSize: 16)),
                onClick: null)
            .Command(p.RefreshCommand)
            .IsEnabled(!p.IsReloading)
            .SubtleButton()
            .MinWidth(40)
            .MinHeight(32)
            .Padding(8, 5)
            .AutomationId("BtnRefreshList")
            .AutomationName(p.IsReloading ? "Refreshing notifications" : "Refresh notifications")
            .ToolTip("Refresh notifications (F5)");

        var toolbarRow = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            sourceFilterCluster.HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Center).Grid(0, 0),
            refreshControl.VAlign(VerticalAlignment.Center).Grid(0, 1));

        var header = VStack(6, filterBar, toolbarRow)
            .Padding(12, p.IsNarrowLayout && p.IsNarrowSearchOpen ? 4 : 8, 12, 8);

        Element mutationBanner = p.MutationError is not null
            ? Border(
                InfoBar("Couldn't update notification", p.MutationError) with
                {
                    Severity = InfoBarSeverity.Error,
                    IsOpen = true,
                    IsClosable = true,
                    OnClosed = p.OnDismissMutationError,
                })
                .Padding(8, 4, 8, 4)
                .AutomationId("MutationErrorInfoBar")
            : Empty();

        var listArea = BuildListArea(p, trimmedQuery);

        return Grid(
            columns: [GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Auto, GridSize.Star(1)],
            header.Grid(0, 0),
            Border(Empty()).Height(1).Background(Theme.DividerStroke).Grid(1, 0),
            mutationBanner.Grid(2, 0),
            listArea.Grid(3, 0));
    }

    private static Element BuildListArea(NotificationListPaneProps p, string trimmedQuery)
    {
        if (p.IsLoading)
        {
            return Border(
                VStack(12,
                    ProgressRing().Size(28, 28).HAlign(HorizontalAlignment.Center),
                    InboxTheme.SecondaryCaption("Loading notifications\u2026").HAlign(HorizontalAlignment.Center)
                ).Center())
                .Padding(24);
        }

        if (p.LoadError is not null)
        {
            return Border(
                VStack(12,
                    InfoBar("Couldn't load notifications", p.LoadError) with
                    {
                        Severity = InfoBarSeverity.Error,
                        IsOpen = true,
                        IsClosable = false,
                    },
                    Button("Retry", onClick: null)
                        .Command(p.RefreshCommand)
                        .AccentButton()
                        .HAlign(HorizontalAlignment.Left)
                        .AutomationId("BtnRetryLoad")
                ).Padding(16).VAlign(VerticalAlignment.Top));
        }

        if (p.VisibleThreads.Count == 0)
        {
            return BuildEmptyState(p, trimmedQuery);
        }

        return Component<ThreadList, ThreadListProps>(
            new ThreadListProps(
                Threads: p.VisibleThreads,
                SelectedThreadId: p.SelectedThreadId,
                IsNarrowLayout: p.IsNarrowLayout,
                IsCompactDensity: p.IsCompactDensity,
                TrimmedQuery: trimmedQuery,
                Now: p.Now,
                ListRef: p.ListRef,
                OnSelectThread: p.Actions.SelectThread,
                OnToggleMute: p.Actions.ToggleMute,
                OnToggleArchive: p.Actions.ToggleArchive));
    }

    private static Element BuildEmptyState(NotificationListPaneProps p, string trimmedQuery)
    {
        var hasSearch = !string.IsNullOrEmpty(trimmedQuery);
        var hasSourceFilter = p.ActiveSourceFilter is not null;
        var hasActiveFilters = hasSearch || hasSourceFilter;

        var emptyTitle = hasActiveFilters
            ? "No matching notifications"
            : p.ActiveFilter == InboxFilter.Archived
                ? "No archived notifications"
                : "You're all caught up";

        var emptyMessage = hasSearch && hasSourceFilter
            ? $"No {InboxTheme.GetDisplayName(p.ActiveSourceFilter!.Value)} notifications matched \"{trimmedQuery}\"."
            : hasSearch
                ? $"No notifications matched \"{trimmedQuery}\"."
                : hasSourceFilter
                    ? $"No {InboxTheme.GetDisplayName(p.ActiveSourceFilter!.Value)} notifications in {(p.ActiveFilter == InboxFilter.Archived ? "Archived" : "Inbox")}."
                    : p.ActiveFilter == InboxFilter.Archived
                        ? "Archived notifications will appear here."
                        : "New activity across GitHub, Teams, Email, and Calendar will appear here.";

        Element emptyAction = hasActiveFilters
            ? Button("Clear filters", p.Actions.ClearFilters)
                .HAlign(HorizontalAlignment.Center)
                .Margin(0, 4, 0, 0)
                .AutomationId("BtnClearEmptyFilters")
            : Empty();

        return Border(
            VStack(8,
                InboxTheme.Glyph(hasActiveFilters ? Glyphs.Search : Glyphs.Inbox, 28, Theme.SecondaryText)
                    .HAlign(HorizontalAlignment.Center),
                TextBlock(emptyTitle)
                    .SemiBold()
                    .HAlign(HorizontalAlignment.Center),
                InboxTheme.SecondaryCaption(emptyMessage)
                    .TextWrapping(TextWrapping.Wrap)
                    .TextAlignment(TextAlignment.Center)
                    .MaxWidth(260),
                emptyAction
            ).Center().Padding(24));
    }
}
