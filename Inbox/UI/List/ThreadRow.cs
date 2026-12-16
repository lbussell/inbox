using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal sealed record ThreadRowProps(NotificationThread Thread, DateTimeOffset Now, InboxActions Actions);

internal sealed class ThreadRow : Component<ThreadRowProps>
{
    // Reactor copies the template root's accessible name to the focusable ListViewItem.
    public static Element Build(NotificationThread thread, DateTimeOffset now, InboxActions actions) =>
        Border(Component<ThreadRow, ThreadRowProps>(new ThreadRowProps(thread, now, actions)))
            .WithContextFlyout(MenuItems(ThreadActions.BuildMenu(thread, actions)))
            .AutomationId($"Thread_{thread.Id}")
            .AutomationName(AccessibleName(thread, now))
            .Set(row => row.DispatcherQueue.TryEnqueue(() => AttachMenuToContainer(row)))
            .WithKey(thread.Id);

    public override Element Render()
    {
        var (hovered, setHovered) = UseState(false);
        var thread = Props.Thread;
        var unread = thread.Section == InboxSection.Inbox;

        var time = InboxTheme.SecondaryCaption(RelativeTime.FormatShort(thread.LastActivityAt, Props.Now))
            .HAlign(HorizontalAlignment.Right)
            .VAlign(VerticalAlignment.Center)
            .ToolTip(RelativeTime.FormatFullDateTime(thread.LastActivityAt))
            .Opacity(hovered && unread ? 0 : 1);

        var read = Button(Icon(FontIcon(Glyphs.Check, fontSize: 14)),
                () => Props.Actions.Move(thread, InboxSection.Read))
            .SubtleButton()
            .Size(28, 28)
            .Padding(4)
            .HAlign(HorizontalAlignment.Right)
            .VAlign(VerticalAlignment.Center)
            .IsTabStop(false)
            .IsVisible(unread && hovered)
            .AutomationId($"Read_{thread.Id}")
            .AutomationName("Mark as read")
            .ToolTip("Mark as read");

        var metadata = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            InboxTheme.SecondaryCaption(thread.Reference)
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .MaxLines(1)
                .WithTrimmedToolTip()
                .VAlign(VerticalAlignment.Center)
                .Margin(0, 0, 8, 0)
                .Grid(0, 0),
            time.Grid(0, 1),
            Border(read).Size(28, 28).HAlign(HorizontalAlignment.Right).Grid(0, 1));

        var title = Body(thread.Title)
            .TextWrapping(TextWrapping.Wrap)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(2)
            .WithTrimmedToolTip();
        if (unread) title = title.SemiBold();

        var summary = Caption(thread.Summary)
            .Foreground(thread.NewActivity == "Checks failed" ? InboxTheme.Closed :
                thread.NewActivity != null && !thread.IsNewThread ? Theme.AccentText : Theme.SecondaryText)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(1)
            .WithTrimmedToolTip()
            .VAlign(VerticalAlignment.Center);
        var activity = Grid(columns: [GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            (thread.IsNewThread ? InboxTheme.UnreadLabel(thread.NewLabel).Margin(0, 0, 6, 0) : Empty()).Grid(0, 0),
            summary.Grid(0, 1)).Margin(0, 4, 0, 0);

        var content = Grid(
            columns: [GridSize.Px(26), GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Auto],
            Octicons.Subject(thread)
                .HAlign(HorizontalAlignment.Left)
                .VAlign(VerticalAlignment.Center)
                .Grid(0, 0),
            metadata.Grid(0, 1),
            title.Grid(1, 1),
            activity.Grid(2, 1));

        return Border(content)
            .Background(Theme.Ref("SubtleFillColorTransparentBrush"))
            .Padding(4, 4, 0, 10)
            .HAlign(HorizontalAlignment.Stretch)
            .OnPointerEntered((_, _) => setHovered(true))
            .OnPointerExited((_, _) => setHovered(false))
            .OnPointerCanceled((_, _) => setHovered(false));
    }

    // Shift+F10 targets the container, which is assigned after the template mounts.
    private static void AttachMenuToContainer(FrameworkElement row)
    {
        for (DependencyObject? parent = VisualTreeHelper.GetParent(row); parent != null;
             parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not ListViewItem item) continue;
            item.ContextFlyout = row.ContextFlyout;
            return;
        }
    }

    private static string AccessibleName(NotificationThread thread, DateTimeOffset now) =>
        $"{(thread.IsNewThread ? "New " : "")}{thread.KindLabel}, {thread.StateLabel}, " +
        $"{(thread.Details?.IsLocked == true ? "locked, " : "")}" +
        $"{thread.Reference}, {thread.Title}, " +
        $"{thread.Summary}, {RelativeTime.FormatAccessible(thread.LastActivityAt, now)}";
}
