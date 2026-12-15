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
    string SearchQuery,
    bool IsLoading,
    bool IsReloading,
    string? LoadError,
    string? MutationError,
    Action OnDismissMutationError,
    bool IsNarrowLayout,
    bool IsNarrowSearchOpen,
    DateTimeOffset Now,
    ElementRef<ListView> ListRef,
    Command RefreshCommand,
    InboxActions Actions);

internal sealed class NotificationListPane : Component<NotificationListPaneProps>
{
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

        // Keep the Button mounted and disabled while reloading so keyboard focus never drops.
        var refreshControl = Button(
                p.IsReloading
                    ? ProgressRing().Size(14, 14)
                    : Icon(FontIcon(Glyphs.Refresh, fontSize: 13)),
                onClick: null)
            .Command(p.RefreshCommand)
            .IsEnabled(!p.IsReloading)
            .SubtleButton()
            .MinWidth(32)
            .MinHeight(32)
            .Padding(6)
            .AutomationId("BtnRefreshList")
            .AutomationName(p.IsReloading ? "Refreshing notifications" : "Refresh notifications")
            .ToolTip("Refresh notifications (F5)");

        var header = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            filterBar.VAlign(VerticalAlignment.Center).Grid(0, 0),
            refreshControl.VAlign(VerticalAlignment.Center).Grid(0, 1))
            .Padding(12, p.IsNarrowLayout && p.IsNarrowSearchOpen ? 4 : 8, 12, 6);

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

        var emptyTitle = hasSearch
            ? "No matching notifications"
            : p.ActiveFilter == InboxFilter.Archived
                ? "No archived notifications"
                : "You're all caught up";

        var emptyMessage = hasSearch
            ? $"No notifications matched \"{trimmedQuery}\"."
            : p.ActiveFilter == InboxFilter.Archived
                ? "Archived notifications will appear here."
                : "New activity across GitHub, Teams, Email, and Calendar will appear here.";

        Element emptyAction = hasSearch
            ? Button("Clear search", p.Actions.ClearFilters)
                .HAlign(HorizontalAlignment.Center)
                .Margin(0, 4, 0, 0)
                .AutomationId("BtnClearEmptyFilters")
            : Empty();

        return Border(
            VStack(8,
                InboxTheme.Glyph(hasSearch ? Glyphs.Search : Glyphs.Inbox, 28, Theme.SecondaryText)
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
