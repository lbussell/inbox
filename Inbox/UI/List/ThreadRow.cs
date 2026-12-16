using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Markdig;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Run = Microsoft.UI.Xaml.Documents.Run;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal sealed record ThreadRowProps(NotificationThread Thread, DateTimeOffset Now, InboxActions Actions, string Summary);

internal sealed class ThreadRow : Component<ThreadRowProps>
{
    // Reactor copies the template root's accessible name to the focusable ListViewItem.
    public static Element Build(NotificationThread thread, DateTimeOffset now, InboxActions actions)
    {
        var summary = Preview(thread);
        return Border(Component<ThreadRow, ThreadRowProps>(new ThreadRowProps(thread, now, actions, summary)))
            .WithContextFlyout(MenuItems(ThreadActions.BuildMenu(thread, actions)))
            .AutomationId($"Thread_{thread.Id}")
            .AutomationName(AccessibleName(thread, now, summary))
            .Set(row => row.DispatcherQueue.TryEnqueue(() => AttachMenuToContainer(row)))
            .WithKey(thread.Id);
    }

    private static string Preview(NotificationThread thread)
    {
        if (thread.Preview is not { } latest) return thread.Summary;
        var label = thread.Summary == latest.Label ? thread.Summary : $"{thread.Summary} · {latest.Label}";
        if (string.IsNullOrWhiteSpace(latest.Message)) return label;
        var message = latest.Message;
        var plain = latest.Kind == ActivityKind.Commit ? message : Markdown.ToPlainText(message);
        var text = string.Join(' ', plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length == 0 ? label : $"{label} · {text}";
    }

    public override Element Render()
    {
        var (hovered, setHovered) = UseState(false);
        var thread = Props.Thread;
        var unread = thread.Section == InboxSection.Inbox;

        var time = InboxTheme.SecondaryCaption(RelativeTime.FormatShort(thread.LastActivityAt, Props.Now))
            .HAlign(HorizontalAlignment.Right)
            .VAlign(VerticalAlignment.Center)
            .ToolTip(RelativeTime.FormatFullDateTime(thread.LastActivityAt));

        var read = Button(HStack(5,
                    Icon(FontIcon(Glyphs.Check, fontSize: 14)).VAlign(VerticalAlignment.Center),
                    Caption("Mark as read").VAlign(VerticalAlignment.Center)),
                () => Props.Actions.Move(thread, InboxSection.Read))
            .SubtleButton()
            .MinHeight(28)
            .Padding(8, 4)
            .HAlign(HorizontalAlignment.Right)
            .VAlign(VerticalAlignment.Center)
            .IsTabStop(false)
            .AutomationId($"Read_{thread.Id}")
            .AutomationName("Mark as read")
            .ToolTip("Mark as read");

        var metadata = Grid(
            columns: [GridSize.Star(1), GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            InboxTheme.SecondaryCaption(thread.Reference)
                .TextTrimming(TextTrimming.CharacterEllipsis)
                .MaxLines(1)
                .WithTrimmedToolTip()
                .VAlign(VerticalAlignment.Center)
                .Margin(0, 0, 8, 0)
                .Grid(0, 0),
            (thread.IsNewThread ? Caption("New").SemiBold().Foreground(Theme.AccentText)
                .VAlign(VerticalAlignment.Center).Margin(0, 0, 10, 0) : Empty()).Grid(0, 1),
            Border(hovered && unread ? read : time).MinHeight(28)
                .HAlign(HorizontalAlignment.Right).Grid(0, 2));

        var title = Body(thread.Title)
            .TextWrapping(TextWrapping.Wrap)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(2)
            .WithTrimmedToolTip();
        if (unread) title = title.SemiBold();

        var summary = Caption("").Foreground(Theme.SecondaryText)
            .Set(text =>
            {
                if (Equals(text.Tag, Props.Summary)) return;
                text.Tag = Props.Summary;
                SetSummary(text, null);
            })
            .OnMount(text => text.ActualThemeChanged += SetSummary)
            .OnUnmount(text => text.ActualThemeChanged -= SetSummary)
            .TextWrapping(TextWrapping.Wrap)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(2)
            .WithTrimmedToolTip()
            .Margin(0, 4, 0, 0);

        var content = Grid(
            columns: [GridSize.Px(26), GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Auto],
            Octicons.Subject(thread)
                .HAlign(HorizontalAlignment.Left)
                .VAlign(VerticalAlignment.Center)
                .Grid(0, 0),
            metadata.Grid(0, 1),
            title.Grid(1, 1),
            summary.Grid(2, 1));

        return Border(content)
            .Background(Theme.Ref("SubtleFillColorTransparentBrush"))
            .Padding(4, 10, 0, 8)
            .HAlign(HorizontalAlignment.Stretch)
            .OnPointerEntered((_, _) => setHovered(true))
            .OnPointerExited((_, _) => setHovered(false))
            .OnPointerCanceled((_, _) => setHovered(false));
    }

    private static void SetSummary(FrameworkElement element, object? _)
    {
        if (element is not TextBlock text || text.Tag is not string summary) return;
        text.Inlines.Clear();
        const string failure = "Checks failed";
        if (summary.StartsWith(failure, StringComparison.Ordinal))
        {
            text.Inlines.Add(new Run
            {
                Text = failure,
                Foreground = ThemeRef.Resolve(InboxTheme.Closed.ResourceKey, element.ActualTheme == ElementTheme.Dark) as Brush,
            });
            summary = summary[failure.Length..];
        }
        if (summary.Length > 0) text.Inlines.Add(new Run { Text = summary });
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

    private static string AccessibleName(NotificationThread thread, DateTimeOffset now, string summary) =>
        $"{(thread.IsNewThread ? "New " : "")}{thread.KindLabel}, {thread.StateLabel}, " +
        $"{(thread.Details?.IsLocked == true ? "locked, " : "")}" +
        $"{thread.Reference}, {thread.Title}, " +
        $"{summary}, {RelativeTime.FormatAccessible(thread.LastActivityAt, now)}";
}
