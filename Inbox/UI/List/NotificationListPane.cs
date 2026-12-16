using Inbox.Models;
using Inbox.Services;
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
    InboxSnapshot Snapshot,
    IReadOnlyList<NotificationThread> VisibleThreads,
    string? SelectedThreadId,
    InboxSection Section,
    ThreadFilters Filters,
    string? ActionError,
    bool IsNarrowLayout,
    double TextScale,
    DateTimeOffset Now,
    ElementRef<ListView> ListRef,
    Command RefreshCommand,
    InboxActions Actions)
{
    public bool CheckingMatches => Snapshot.PendingDetails > 0 &&
        (Filters.Status != StatusFilter.Any || !string.IsNullOrWhiteSpace(Filters.Query));
}

internal sealed class NotificationListPane : Component<NotificationListPaneProps>
{
    public override Element Render()
    {
        var p = Props;
        var snapshot = p.Snapshot;
        var repositories = UseMemo(() =>
        {
            var names = snapshot.Threads.Select(t => t.Repository).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase);
            return new[] { "All repositories" }.Concat(names).ToArray();
        }, snapshot.Threads);

        var tabs = SelectorBar(
            items: [SelectorBarItem("Inbox"), SelectorBarItem("Read"), SelectorBarItem("Done")],
            selectedIndex: (int)p.Section,
            onSelectedIndexChanged: i =>
            {
                if (i is >= 0 and <= 2 && i != (int)p.Section)
                    p.Actions.SetSection((InboxSection)i);
            })
            .HAlign(HorizontalAlignment.Left)
            .Margin(-12, 0, 0, 0)
            .AutomationId("InboxFilterSelectorBar")
            .AutomationName("Notification sections");

        var refresh = Button(snapshot.IsRefreshing
                ? ProgressRing().Size(16, 16)
                : Icon(FontIcon(Glyphs.Refresh, fontSize: 16)), onClick: null)
            .Command(p.RefreshCommand)
            .IsEnabled(!snapshot.IsRefreshing && snapshot.PendingMoves == 0)
            .SubtleButton()
            .Size(32, 32)
            .Padding(6)
            .AutomationId("BtnRefreshList")
            .AutomationName(snapshot.IsRefreshing ? "Refreshing notifications" : "Refresh notifications")
            .ToolTip("Refresh notifications (F5)");

        var header = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            tabs.VAlign(VerticalAlignment.Center).Grid(0, 0),
            refresh.VAlign(VerticalAlignment.Center).Grid(0, 1));

        var filters = ThreadFilterBar.Build(repositories, p.Filters, p.TextScale, p.Actions.SetFilters);
        var controls = VStack(8, header, filters, BuildStatus(p))
            .Padding(16, 6, 16, 10);

        var message = p.ActionError ?? snapshot.RefreshError;
        Element banner = message == null ? Empty() :
            (InfoBar(p.ActionError == null ? "Couldn’t sync GitHub" : "Couldn’t complete the action", message) with
            {
                Severity = InfoBarSeverity.Error,
                IsOpen = true,
                IsClosable = p.ActionError != null,
                OnClosed = () => p.Actions.ReportError(null),
            }).Margin(12, 8, 12, 0).AutomationId("InboxError");

        return Grid(
            columns: [GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Auto, GridSize.Star(1)],
            controls.Grid(0, 0),
            Border(Empty()).Height(1).Background(Theme.DividerStroke).Grid(1, 0),
            banner.Grid(2, 0),
            BuildListArea(p).Grid(3, 0));
    }

    private static Element BuildStatus(NotificationListPaneProps p)
    {
        var snapshot = p.Snapshot;
        var count = p.VisibleThreads.Count;
        var loading = !snapshot.HasLoadedAllPages && snapshot.IsRefreshing;
        var countLabel = count == 1 ? "1 notification" : $"{count:N0} notifications";
        var label = loading ? $"Loading · {count:N0} so far" : countLabel;
        if (!loading && snapshot.PendingDetails > 0 && p.Section != InboxSection.Read)
            label = $"{countLabel} · Updating states ({snapshot.PendingDetails:N0} left)";
        Element action = Empty();
        if (snapshot.PendingMoves > 1)
        {
            label = $"Moving to Done · {snapshot.PendingMoves:N0} left";
            action = Button("Stop", p.Actions.CancelMoves).SubtleButton()
                .AutomationName("Stop moving notifications to Done");
        }
        else if (p.Section == InboxSection.Read)
        {
            var filtered = p.Filters != ThreadFilters.Empty;
            var title = filtered ? "Move matches to Done" : "Move all to Done";
            action = Button(
                    HStack(6, Icon(FontIcon(Glyphs.Done, fontSize: 14)), TextBlock(title)),
                    p.Actions.MoveAllToDone)
                .SubtleButton()
                .MinHeight(32)
                .Padding(8, 4)
                .IsEnabled(count > 0 && snapshot.HasLoadedAllPages && snapshot.PendingMoves == 0 && !p.CheckingMatches)
                .AutomationId("BtnMoveAllToDone")
                .AutomationName(title)
                .ToolTip(loading ? "Waiting for all notifications to load" :
                    p.CheckingMatches ? "Waiting for GitHub states and authors to finish loading" :
                    $"Move {countLabel} to Done on GitHub");
        }

        var status = InboxTheme.SecondaryCaption(label).VAlign(VerticalAlignment.Center)
            .TextTrimming(TextTrimming.CharacterEllipsis).MaxLines(1).WithTrimmedToolTip()
            .AutomationId("NotificationCount");
        Element line = p.TextScale > 1.3 && (p.Section == InboxSection.Read || snapshot.PendingMoves > 1)
            ? VStack(4, status, action)
            : Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
                status.Grid(0, 0), action.VAlign(VerticalAlignment.Center).Grid(0, 1));
        if (!loading && p.Section == InboxSection.Read && p.CheckingMatches && snapshot.PendingMoves == 0)
            return VStack(4, line,
                InboxTheme.SecondaryCaption($"Checking matches · {snapshot.PendingDetails:N0} items left")
                    .TextWrapping(TextWrapping.Wrap).AutomationId("CheckingMatches"));
        return line;
    }

    private static Element BuildListArea(NotificationListPaneProps p)
    {
        if (p.VisibleThreads.Count > 0)
            return Component<ThreadList, ThreadListProps>(new ThreadListProps(
                p.VisibleThreads, p.SelectedThreadId, p.IsNarrowLayout, p.Now, p.ListRef, p.Actions))
                .WithKey(p.Section.ToString());

        if (p.Snapshot.RefreshError != null && p.Snapshot.Threads.Count == 0)
            return Button("Retry", onClick: null).Command(p.RefreshCommand).AccentButton()
                .HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Top)
                .Margin(16).AutomationId("BtnRetryLoad");

        if ((!p.Snapshot.HasLoadedAllPages && p.Snapshot.IsRefreshing) || p.CheckingMatches)
            return VStack(12,
                ProgressRing().Size(28, 28).HAlign(HorizontalAlignment.Center),
                InboxTheme.SecondaryCaption(p.Filters == ThreadFilters.Empty
                    ? "Loading GitHub notifications…" : "Looking for matches…")).Center();

        var hasFilters = p.Filters != ThreadFilters.Empty;
        var (title, message) = p.Section switch
        {
            _ when hasFilters => ("No matches", "Try a different search or clear your filters."),
            InboxSection.Read => ("Nothing in Read", "Mark a notification as read to move it here."),
            InboxSection.Done => ("Nothing in Done", "Completed notifications appear here until there’s new activity."),
            _ => ("You’re all caught up", "New issue and pull request notifications will appear here."),
        };
        Element clear = hasFilters
            ? Button("Clear filters", () => p.Actions.SetFilters(ThreadFilters.Empty))
                .HAlign(HorizontalAlignment.Center).Margin(0, 4, 0, 0).AutomationId("BtnClearEmptyFilters")
            : Empty();

        return VStack(8,
            InboxTheme.Glyph(hasFilters ? Glyphs.Search : Glyphs.Inbox, 28, Theme.SecondaryText)
                .HAlign(HorizontalAlignment.Center),
            TextBlock(title).SemiBold().HAlign(HorizontalAlignment.Center),
            InboxTheme.SecondaryCaption(message).TextWrapping(TextWrapping.Wrap)
                .TextAlignment(TextAlignment.Center).MaxWidth(260),
            clear).Center().Padding(24);
    }
}
