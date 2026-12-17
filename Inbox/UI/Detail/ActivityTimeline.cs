using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Layout;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using MenuFlyoutItemBase = Microsoft.UI.Reactor.Core.MenuFlyoutItemBase;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal static class ActivityTimeline
{
    public const double ColumnMaxWidth = 920.0;
    // A page contains 50 events plus date headings and inline reviews.
    // Bound the number of Markdown views kept alive for a large conversation.
    private const int MeasuredRowLimit = 100;

    public static Element Build(NotificationThread thread, IReadOnlyList<TimelineEntry> entries,
        double horizontalPadding, double badgeSize, Action<string?> onError)
    {
        return (ItemsView(entries, keySelector: e => e.Key,
                viewBuilder: (entry, _) => entry switch
                {
                    TimelineEntry.Day day => DayHeader(day),
                    TimelineEntry.Divider divider => ReadDivider(divider, thread.LastReadAt),
                    TimelineEntry.Event activity => EventRow(thread, activity, badgeSize, onError),
                    _ => throw new InvalidOperationException("Unknown timeline row."),
                }) with
            {
                SelectionMode = ItemsViewSelectionMode.None,
                IsItemInvokedEnabled = false,
            })
            .Set(view =>
            {
                if (entries.Count <= MeasuredRowLimit && view.Layout is not TimelineLayout)
                    view.Layout = new TimelineLayout();
                else if (entries.Count > MeasuredRowLimit && view.Layout is TimelineLayout)
                    view.Layout = new StackLayout();
                WheelScrolling.Enable(view);
            })
            .Resources(r => r
                .Set("ItemContainerPointerOverBackground", "transparent")
                .Set("ItemContainerPressedBackground", "transparent"))
            .Padding(horizontalPadding, 16, horizontalPadding, 24)
            .AutomationId("TimelineScrollView")
            .AutomationName($"{thread.Title}, activity timeline");
    }

    // A single tall comment can move StackLayout's estimated scroll origin
    // by several screens. Measure ordinary timelines once at their real widths.
    private sealed partial class TimelineLayout : NonVirtualizingLayout
    {
        protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
        {
            var height = 0d;
            var width = Math.Min(ColumnMaxWidth, availableSize.Width);
            var size = new Size(width, double.PositiveInfinity);
            foreach (var child in context.Children)
            {
                child.Measure(size);
                height += child.DesiredSize.Height;
            }
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
        {
            var y = 0d;
            foreach (var child in context.Children)
            {
                child.Arrange(new Rect(0, y, finalSize.Width, child.DesiredSize.Height));
                y += child.DesiredSize.Height;
            }
            return finalSize;
        }
    }

    private static Element DayHeader(TimelineEntry.Day day) =>
        ItemContainer(InboxTheme.SecondaryBody(day.Label).SemiBold()
                .Margin(0, day.First ? 0 : 12, 0, 8))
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
                SetRuleBrush(line, null);
            })
            .OnMount(line => line.ActualThemeChanged += SetRuleBrush)
            .OnUnmount(line => line.ActualThemeChanged -= SetRuleBrush)
            .AccessibilityHidden();

    private static void SetRuleBrush(FrameworkElement element, object? _)
    {
        if (element is Microsoft.UI.Xaml.Shapes.Line line)
            line.Stroke = ThemeRef.Resolve(Theme.SecondaryText.ResourceKey, line.ActualTheme == ElementTheme.Dark) as Brush;
    }

    private static Element ReadDivider(TimelineEntry.Divider divider, DateTimeOffset? lastRead)
    {
        var next = divider.NewBelow ? "New activity" : "Previously seen";
        var description = divider.NewBelow ? "Previously seen above, new activity below" :
            "New activity above, previously seen below";
        var tip = lastRead is { } date ? $"Last read {RelativeTime.FormatFullDateTime(date)}" : description;
        var rule = Grid(columns: [GridSize.Star(1), GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            Dots().Grid(0, 0),
            InboxTheme.SecondaryBody(next).SemiBold().Margin(12, 0).Grid(0, 1),
            Dots().Grid(0, 2)).Margin(0, 12, 0, 12).ToolTip(tip);
        return ItemContainer(rule).MaxWidth(ColumnMaxWidth).HAlign(HorizontalAlignment.Stretch)
            .IsTabStop(false).AutomationId("ReadBoundary").AutomationName(description).FullDescription(tip);
    }

    private static Element EventRow(NotificationThread thread, TimelineEntry.Event entry, double badgeSize,
        Action<string?> onError)
    {
        var activity = entry.Activity;
        var fullDateTime = RelativeTime.FormatFullDateTime(activity.Timestamp);
        var hasBody = !string.IsNullOrWhiteSpace(activity.Body);
        var comment = hasBody && activity.Kind is ActivityKind.Comment or ActivityKind.Opened or ActivityKind.Review;
        // The card stroke overlays the top and right edges. Leave four
        // visible DIPs around the hover surface, including above the divider.
        var inset = comment ? 5 : 4;
        var rail = Rail(thread, entry, comment, badgeSize, inset, onError);
        var heading = Heading(entry, fullDateTime, thread.LastReadAt, badgeSize, inset, onError);
        var content = comment
            ? Comment(heading, Component<MarkdownBody, (string, string)>((activity.Body, thread.Repository)))
            : CompactEvent(heading, activity);
        var row = Grid(columns: [GridSize.Px(badgeSize), GridSize.Star(1)], rows: [GridSize.Auto],
            rail.Grid(0, 0), content.Margin(12, 0, 0, entry.Last ? 4 : 12).Grid(0, 1));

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

    private static Element Rail(NotificationThread thread, TimelineEntry.Event entry, bool comment, double size,
        double inset, Action<string?> onError)
    {
        var activity = entry.Activity;
        var badge = comment ? GitHubLinks.Avatar(activity.Actor, activity.AvatarUrl, size, activity.ActorUrl, onError) :
            Border(Octicons.Event(activity, thread, size * 0.625).Center())
                .Size(size, size).CornerRadius(size / 2)
                .WithBorder(Theme.ControlStrokeSecondary, 1).Background(Theme.CardBackground);
        return Grid(columns: [GridSize.Star(1)], rows: [GridSize.Auto, GridSize.Star(1)],
            badge.HAlign(HorizontalAlignment.Center).Margin(0, inset, 0, 4).Grid(0, 0),
            (entry.Last ? Empty() : Connector()).Grid(1, 0));

        static Element Connector() => Border(Empty()).Width(2).Background(Theme.ControlStrokeSecondary)
            .HAlign(HorizontalAlignment.Center).VAlign(VerticalAlignment.Stretch);
    }

    private static Element Heading(TimelineEntry.Event entry, string date, DateTimeOffset? lastRead, double badgeSize,
        double inset, Action<string?> onError)
    {
        var activity = entry.Activity;
        var actor = GitHubLinks.Metadata(activity.Actor, activity.ActorUrl, $"Open {activity.Actor} on GitHub",
            onError, strong: true).AutomationId($"Actor_{activity.Id}");
        var action = GitHubLinks.Caption(activity.ActionText).TextWrapping(TextWrapping.NoWrap)
            .TextTrimming(TextTrimming.CharacterEllipsis).WithTrimmedToolTip();
        var time = GitHubLinks.Caption($"at {RelativeTime.FormatTimeOfDay(activity.Timestamp)}")
            .TextWrapping(TextWrapping.NoWrap).ToolTip(date).AutomationId($"Time_{activity.Id}");
        Element tail = time.Flex(shrink: 0);
        if (activity.Target is { Length: > 0 } target)
        {
            var label = activity.Kind == ActivityKind.Commit
                ? $"Open commit {target} on GitHub" : $"Open discussion on {target} on GitHub";
            var link = GitHubLinks.Metadata(target, activity.Url, label, onError, code: true)
                .AutomationId($"Target_{activity.Id}");
            // Measure the actor and action before the path. Keep the time
            // adjacent to a short target and reserve its full width.
            tail = Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
                    link.VAlign(VerticalAlignment.Bottom).Grid(0, 0),
                    time.Margin(4, 0, 0, 0).Grid(0, 1))
                .HAlign(HorizontalAlignment.Left).Flex(grow: 1, basis: 0, minWidth: 124);
        }
        var text = FlexRow(actor.Flex(shrink: 1), action.Flex(shrink: activity.Target == null ? 1 : 0), tail)
            with { Wrap = FlexWrap.NoWrap, AlignItems = FlexAlign.Baseline, ColumnGap = 4 };
        var hint = lastRead is { } read ? $"New since {RelativeTime.FormatFullDateTime(read)}" : "New activity";
        var marker = entry.IsNew
            ? Border(Empty()).Size(8, 8).CornerRadius(4).Background(Theme.Accent)
                .Center()
                .ToolTip(hint).AutomationName("New").AutomationId($"New_{activity.Id}")
            : Empty();
        var open = activity.Url is { } url
            ? Button(Icon(FontIcon(Glyphs.Open, fontSize: badgeSize / 2)), () => ThreadActions.Open(url, onError))
                .BrowserLink().SubtleButton().Size(badgeSize, badgeSize).Padding(6)
                .ToolTip("Open on GitHub").AutomationId($"OpenActivity_{activity.Id}")
                .AutomationName($"Open {activity.Actor}’s activity on GitHub, {date}")
            : Empty();
        // Align the dot and open button to the badge even without a permalink.
        var commands = Grid(columns: [GridSize.Px(24), GridSize.Px(badgeSize)], rows: [GridSize.Px(badgeSize)],
            marker.Grid(0, 0), open.Grid(0, 1)).VAlign(VerticalAlignment.Top);
        return Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
                text.VAlign(VerticalAlignment.Center).Grid(0, 0), commands.Grid(0, 1))
            .Padding(12, inset, inset, 4);
    }

    private static Element CompactEvent(Element heading, ActivityEvent activity)
    {
        return string.IsNullOrWhiteSpace(activity.Body) ? heading :
            VStack(0, heading, Body(activity.Body).IsTextSelectionEnabled().TextWrapping(TextWrapping.Wrap)
                .Margin(12, 0, 12, 4));
    }

    private static Element Comment(Element heading, Element body)
    {
        var card = Border(Empty()).Background(Theme.CardBackground)
            .WithBorder(Theme.CardStroke, 1).CornerRadius(InboxTheme.ControlCornerRadius);
        var content = VStack(0, heading, Border(Empty()).Height(1).Background(Theme.DividerStroke),
            Border(body).Padding(12));
        return Grid(columns: [GridSize.Star(1)], rows: [GridSize.Auto], card.Grid(0, 0), content.Grid(0, 0));
    }
}
