using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Run = Microsoft.UI.Xaml.Documents.Run;
using MenuFlyoutItemBase = Microsoft.UI.Reactor.Core.MenuFlyoutItemBase;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal sealed record TimelineEntry(
    string Key,
    string? DayLabel,
    bool IsFirstDay,
    ActivityEvent? Activity,
    int EventIndex,
    int TotalEvents,
    bool IsFirstInDay,
    bool IsLastInDay);

/// <summary>
/// Chronological activity timeline built declaratively on Reactor's ItemsView + ItemContainer.
/// </summary>
internal static class ActivityTimeline
{
    public const double ColumnMaxWidth = 840.0;

    public static IReadOnlyList<TimelineEntry> BuildEntries(
        IReadOnlyList<ActivityEvent> activities,
        DateTimeOffset now)
    {
        var entries = new List<TimelineEntry>(activities.Count + 4);
        var dayGroups = activities.GroupBy(a => a.Timestamp.ToLocalTime().Date).ToArray();
        var totalEvents = activities.Count;
        var runningIndex = 0;

        for (var g = 0; g < dayGroups.Length; g++)
        {
            var group = dayGroups[g];
            var dayItems = group.ToArray();
            var dayLabel = RelativeTime.FormatDayGroup(dayItems[0].Timestamp, now);

            entries.Add(new TimelineEntry(
                Key: $"day-{group.Key:yyyyMMdd}",
                DayLabel: dayLabel,
                IsFirstDay: g == 0,
                Activity: null,
                EventIndex: 0,
                TotalEvents: totalEvents,
                IsFirstInDay: false,
                IsLastInDay: false));

            for (var i = 0; i < dayItems.Length; i++)
            {
                runningIndex++;
                entries.Add(new TimelineEntry(
                    Key: dayItems[i].Id,
                    DayLabel: null,
                    IsFirstDay: false,
                    Activity: dayItems[i],
                    EventIndex: runningIndex,
                    TotalEvents: totalEvents,
                    IsFirstInDay: i == 0,
                    IsLastInDay: i == dayItems.Length - 1));
            }
        }

        return entries;
    }

    public static Element Build(
        NotificationThread thread,
        IReadOnlyList<TimelineEntry> entries,
        double horizontalPadding,
        Action<string?> onError)
    {
        return (ItemsView(
                entries,
                keySelector: e => e.Key,
                viewBuilder: (entry, _) => entry.DayLabel is not null
                    ? BuildDayHeaderItem(entry.DayLabel, entry.IsFirstDay)
                    : BuildEventRow(
                        thread,
                        entry.Activity!,
                        entry.IsFirstInDay,
                        entry.IsLastInDay,
                        entry.EventIndex,
                        entry.TotalEvents,
                        onError)) with
            {
                SelectionMode = ItemsViewSelectionMode.None,
                IsItemInvokedEnabled = false,
            })
            .Resources(r => r
                .Set("ItemContainerPointerOverBackground", "transparent")
                .Set("ItemContainerPressedBackground", "transparent"))
            .Padding(horizontalPadding, 14, horizontalPadding, 24)
            .AutomationId("TimelineScrollView")
            .AutomationName($"{thread.Title}, activity timeline");
    }

    private static Element BuildDayHeaderItem(string dayLabel, bool isFirstDay) =>
        ItemContainer(
            TextBlock(dayLabel)
                .SemiBold()
                .Foreground(Theme.SecondaryText)
                .Margin(0, isFirstDay ? 0 : 12, 0, 10))
            .MaxWidth(ColumnMaxWidth)
            .HAlign(HorizontalAlignment.Stretch)
            .IsTabStop(false)
            .AutomationName(dayLabel);

    private static Element BuildEventRow(
        NotificationThread thread,
        ActivityEvent activity,
        bool isFirstInDay,
        bool isLastInDay,
        int positionInSet,
        int sizeOfSet,
        Action<string?> onError)
    {
        var eventBadge = Border(Octicons.Event(activity.Kind, thread).Center())
            .Size(32, 32)
            .CornerRadius(16)
            .Background(Theme.CardBackground)
            .WithBorder(Theme.CardStroke, 1)
            .Margin(0, 6, 0, 0);

        Element topSegment = isFirstInDay
            ? Empty()
            : Border(Empty())
                .Width(1.5)
                .Height(6)
                .Background(Theme.CardStroke)
                .HAlign(HorizontalAlignment.Center);

        Element bottomSegment = isLastInDay
            ? Empty()
            : Border(Empty())
                .Width(1.5)
                .Background(Theme.CardStroke)
                .HAlign(HorizontalAlignment.Center)
                .VAlign(VerticalAlignment.Stretch);

        var rail = Grid(
            columns: [GridSize.Px(32)],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Star(1)],
            topSegment.Grid(0, 0),
            eventBadge.Grid(1, 0),
            bottomSegment.Grid(2, 0))
            .Margin(0, 0, 12, 0);

        var isNew = thread.IsNewActivity(activity);
        var actorHeadlineBlock = Body("")
            .TextWrapping(TextWrapping.Wrap)
            .Margin(0, 0, 12, 0)
            .Set(tb =>
            {
                if (Equals(tb.Tag, activity)) return;
                tb.Tag = activity;
                tb.Inlines.Clear();
                tb.Inlines.Add(GitHubLinks.Text(activity.Actor, activity.ActorUrl,
                    $"Open {activity.Actor} on GitHub", strong: true));
                tb.Inlines.Add(new Run { Text = $" {activity.ActionText}" });
                if (activity.Target is not { Length: > 0 } target) return;
                tb.Inlines.Add(new Run { Text = " " });
                var commit = activity.Kind == ActivityKind.Commit;
                tb.Inlines.Add(GitHubLinks.Text(target, activity.Url,
                    commit ? $"Open commit {target} on GitHub" : $"Open discussion on {target} on GitHub", code: true));
            });

        var formattedTime = RelativeTime.FormatTimeOfDay(activity.Timestamp);
        var fullDateTime = RelativeTime.FormatFullDateTime(activity.Timestamp);

        var time = InboxTheme.SecondaryCaption("").VAlign(VerticalAlignment.Center)
            .ToolTip(fullDateTime)
            .Set(text =>
            {
                var stamp = (activity.Url, fullDateTime);
                if (Equals(text.Tag, stamp)) return;
                text.Tag = stamp;
                text.Inlines.Clear();
                text.Inlines.Add(GitHubLinks.Text(formattedTime, activity.Url, $"Open activity from {fullDateTime} on GitHub"));
            });
        var newHint = thread.LastReadAt is { } read
            ? $"New since your last read on {RelativeTime.FormatFullDateTime(read)}"
            : "This conversation hasn’t been marked as read yet";
        var timeBlock = (isNew ? (Element)HStack(8, InboxTheme.UnreadLabel("New").ToolTip(newHint), time) : time)
            .VAlign(VerticalAlignment.Top).Margin(0, 2, 0, 0);

        var cardHeader = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            actorHeadlineBlock.Grid(0, 0),
            timeBlock.Grid(0, 1));

        var bodyText = Component<MarkdownBody, (string, string)>((activity.Body, thread.Repository));

        var card = Border(string.IsNullOrWhiteSpace(activity.Body) ? cardHeader :
                VStack(8, cardHeader, bodyText))
            .Background(Theme.CardBackground)
            .WithBorder(Theme.CardStroke, 1)
            .CornerRadius(InboxTheme.ControlCornerRadius)
            .Padding(16, 12)
            .Margin(0, 0, 0, isLastInDay ? 4 : 8);

        var actions = new List<MenuFlyoutItemBase>();
        if (activity.Url is { } url)
        {
            actions.Add(MenuItem("Open on GitHub", () => ThreadActions.Open(url, onError)) with
            {
                IconElement = FontIcon(Glyphs.Open, fontSize: 16),
            });
            actions.Add(MenuItem("Copy link", () => ThreadActions.CopyText(url.AbsoluteUri, onError)) with
            {
                IconElement = FontIcon(Glyphs.Link, fontSize: 16),
            });
        }
        actions.Add(MenuItem("Copy message", () =>
            ThreadActions.CopyText($"{activity.Actor} {activity.Headline}\n{activity.Body}", onError)) with
        {
            IconElement = FontIcon(Glyphs.Copy, fontSize: 16),
        });

        var rowGrid = Grid(
            columns: [GridSize.Auto, GridSize.Star(1)],
            rows: [GridSize.Auto],
            rail.Grid(0, 0),
            card.Grid(0, 1));

        return ItemContainer(rowGrid)
            .MaxWidth(ColumnMaxWidth)
            .HAlign(HorizontalAlignment.Stretch)
            .IsTabStop(true)
            .WithContextFlyout(MenuItems(actions.ToArray()))
            .PositionInSet(positionInSet, sizeOfSet)
            .FullDescription(activity.Body)
            .AutomationId($"ActivityItem_{activity.Id}")
            .AutomationName($"{(isNew ? "New, " : "")}{activity.Actor} {activity.Headline}, {fullDateTime}");
    }
}
