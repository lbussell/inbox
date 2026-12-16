using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MenuFlyoutItemBase = Microsoft.UI.Reactor.Core.MenuFlyoutItemBase;
using Part = Inbox.UI.Detail.GitHubLinks.Part;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal static class ActivityTimeline
{
    public const double ColumnMaxWidth = 920.0;

    public static Element Build(NotificationThread thread, IReadOnlyList<TimelineEntry> entries,
        double horizontalPadding, Action<string?> onError)
    {
        return (ItemsView(entries, keySelector: e => e.Key,
                viewBuilder: (entry, _) => entry switch
                {
                    TimelineEntry.Day day => DayHeader(day),
                    TimelineEntry.Divider divider => ReadDivider(divider, thread.LastReadAt),
                    TimelineEntry.Event activity => EventRow(thread, activity, onError),
                    _ => throw new InvalidOperationException("Unknown timeline row."),
                }) with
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

    private static Element DayHeader(TimelineEntry.Day day) =>
        ItemContainer(Body(day.Label).FontSize(13).SemiBold().Foreground(InboxTheme.Muted)
                .Margin(0, day.First ? 0 : 12, 0, 10))
            .MaxWidth(ColumnMaxWidth).HAlign(HorizontalAlignment.Stretch)
            .IsTabStop(false).AutomationName(day.Label);

    private static Element Dots() =>
        (Line(0, 1, 100, 1) with { StrokeThickness = 2 })
            .Height(3).HAlign(HorizontalAlignment.Stretch).VAlign(VerticalAlignment.Center)
            .Set(line =>
            {
                line.Stretch = Stretch.Fill;
                line.StrokeDashArray = new DoubleCollection { 0.25, 2.5 };
                line.StrokeDashCap = PenLineCap.Round;
                line.Stroke = ThemeRef.Resolve(Theme.Accent.ResourceKey, line.ActualTheme == ElementTheme.Dark) as Brush;
            }).AccessibilityHidden();

    private static Element ReadDivider(TimelineEntry.Divider divider, DateTimeOffset? lastRead)
    {
        var next = divider.NewBelow ? "New activity" : "Previously seen";
        var description = divider.NewBelow ? "Previously seen above, new activity below" :
            "New activity above, previously seen below";
        var tip = lastRead is { } date ? $"Last read {RelativeTime.FormatFullDateTime(date)}" : description;
        var rule = Grid(columns: [GridSize.Star(1), GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            Dots().Grid(0, 0),
            Body(next).FontSize(13).SemiBold().Foreground(Theme.AccentText).Margin(12, 0).Grid(0, 1),
            Dots().Grid(0, 2)).Margin(0, 12, 0, 12).ToolTip(tip);
        return ItemContainer(rule).MaxWidth(ColumnMaxWidth).HAlign(HorizontalAlignment.Stretch)
            .IsTabStop(false).AutomationId("ReadBoundary").AutomationName(description).FullDescription(tip);
    }

    private static Element EventRow(NotificationThread thread, TimelineEntry.Event entry, Action<string?> onError)
    {
        var activity = entry.Activity;
        var fullDateTime = RelativeTime.FormatFullDateTime(activity.Timestamp);
        var hasBody = !string.IsNullOrWhiteSpace(activity.Body);
        var comment = hasBody && activity.Kind is ActivityKind.Comment or ActivityKind.Opened or ActivityKind.Review;
        var rail = Rail(thread, entry, comment, onError);
        var heading = Heading(entry, fullDateTime, thread.LastReadAt);
        var content = comment
            ? Comment(heading, Component<MarkdownBody, (string, string)>((activity.Body, thread.Repository)))
            : CompactEvent(heading, activity);
        var row = Grid(columns: [GridSize.Px(40), GridSize.Star(1)], rows: [GridSize.Auto],
            rail.Grid(0, 0), content.Margin(14, 0, 0, entry.Last ? 4 : 12).Grid(0, 1));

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

        return ItemContainer(row)
            .MaxWidth(ColumnMaxWidth).HAlign(HorizontalAlignment.Stretch)
            .IsTabStop(true).WithContextFlyout(MenuItems(actions.ToArray()))
            .PositionInSet(entry.Position, entry.Count).FullDescription(activity.Body)
            .AutomationId($"ActivityItem_{activity.Id}")
            .AutomationName($"{(entry.IsNew ? "New, " : "")}{activity.Actor} {activity.Headline}, {fullDateTime}");
    }

    private static Element Rail(NotificationThread thread, TimelineEntry.Event entry, bool comment, Action<string?> onError)
    {
        var activity = entry.Activity;
        var badge = comment ? GitHubLinks.Avatar(activity.Actor, activity.AvatarUrl, 38, activity.ActorUrl, onError) :
            Border(Octicons.Event(activity, thread).Center())
                .Size(30, 30).CornerRadius(15).Background(InboxTheme.CodeFill);
        var lead = comment ? 1 : 3;
        return Grid(columns: [GridSize.Star(1)], rows: [GridSize.Px(lead), GridSize.Auto, GridSize.Star(1)],
            (entry.First ? Empty() : Connector()).Grid(0, 0),
            badge.HAlign(HorizontalAlignment.Center).Grid(1, 0),
            (entry.Last ? Empty() : Connector().Margin(0, 4, 0, 0)).Grid(2, 0));

        static Element Connector() => Border(Empty()).Width(1.5).Background(InboxTheme.Outline)
            .HAlign(HorizontalAlignment.Center).VAlign(VerticalAlignment.Stretch);
    }

    private static Element Heading(TimelineEntry.Event entry, string date, DateTimeOffset? lastRead)
    {
        var activity = entry.Activity;
        var parts = new List<Part>
        {
            new(activity.Actor, activity.ActorUrl, $"Open {activity.Actor} on GitHub", Strong: true),
            new($" {activity.ActionText}", Muted: true),
        };
        if (activity.Target is { Length: > 0 } target)
        {
            parts.Add(new Part(" "));
            var label = activity.Kind == ActivityKind.Commit
                ? $"Open commit {target} on GitHub" : $"Open discussion on {target} on GitHub";
            parts.Add(new Part(target, activity.Url, label, Code: true));
        }
        parts.Add(new Part(" at ", Muted: true));
        parts.Add(new Part(RelativeTime.FormatTimeOfDay(activity.Timestamp), activity.Url,
            $"Open activity from {date} on GitHub", Muted: true, Tip: date));
        var text = GitHubLinks.Metadata(parts.ToArray()).VAlign(VerticalAlignment.Center);
        var hint = lastRead is { } read ? $"New since {RelativeTime.FormatFullDateTime(read)}" : "New activity";
        var marker = entry.IsNew
            ? Border(Empty()).Size(8, 8).CornerRadius(4).Background(Theme.Accent)
                .VAlign(VerticalAlignment.Center).Margin(12, 0, 0, 0)
                .ToolTip(hint).AutomationName("New").AutomationId($"New_{activity.Id}")
            : Empty();
        return Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            text.Grid(0, 0), marker.Grid(0, 1));
    }

    private static Element CompactEvent(Element heading, ActivityEvent activity)
    {
        var content = string.IsNullOrWhiteSpace(activity.Body) ? heading :
            VStack(3, heading, Body(activity.Body).IsTextSelectionEnabled().TextWrapping(TextWrapping.Wrap));
        return Border(content).MinHeight(36).Padding(0, 7).VAlign(VerticalAlignment.Top);
    }

    private static Element Comment(Element heading, Element body)
    {
        var top = Border(heading).Background(InboxTheme.Inset).Padding(16, 9)
            .CornerRadius(new CornerRadius(5, 5, 0, 0))
            .BorderBrush(InboxTheme.Outline).BorderThickness(0, 0, 0, 1);
        var box = Border(VStack(0, top, Border(body).Padding(16, 14)))
            .Background(InboxTheme.Canvas).WithBorder(InboxTheme.Outline, 1).CornerRadius(6);
        // Continue the comment header into a small speech-bubble tail beside the avatar.
        var pointer = Border(Empty()).Size(10, 10).Background(InboxTheme.Inset)
            .BorderBrush(InboxTheme.Outline).BorderThickness(1, 0, 0, 1)
            .HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Top).Margin(-4, 15, 0, 0)
            .Set(el => el.RenderTransform = new RotateTransform { Angle = 45, CenterX = 5, CenterY = 5 })
            .IsHitTestVisible(false).AccessibilityHidden();
        return Grid(columns: [GridSize.Star(1)], rows: [GridSize.Auto], box.Grid(0, 0), pointer.Grid(0, 0));
    }
}
