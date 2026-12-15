using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

/// <summary>
/// Thread title and crisp Fluent 2 header actions (Archive/Restore + More overflow flyout).
/// Uses standard subtle Buttons instead of CommandBar so the ellipsis icon renders cleanly at 16px
/// without CommandBar's legacy clipped EllipsisIcon template.
/// </summary>
internal static class DetailHeader
{
    public static Element Build(
        NotificationThread thread,
        bool isNarrow,
        ElementRef<Control> detailFocusRef,
        Action<string, bool> onToggleMute,
        Action<string, bool> onToggleArchive)
    {
        var titleBlock = SubHeading(thread.Title)
            .TextWrapping(isNarrow ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(isNarrow ? 2 : 1)
            .WithTrimmedToolTip()
            .VAlign(VerticalAlignment.Center)
            .AutomationId("DetailThreadTitle");

        var archiveLabel = thread.IsArchived ? "Restore" : "Archive";
        var archiveTooltip = thread.IsArchived ? "Restore to Inbox" : "Move to Archived";

        var archiveButton = Button(
                HStack(6,
                    Icon(FontIcon(thread.IsArchived ? Glyphs.Restore : Glyphs.Archive, fontSize: 16)),
                    TextBlock(archiveLabel).VAlign(VerticalAlignment.Center)),
                () => onToggleArchive(thread.Id, !thread.IsArchived))
            .SubtleButton()
            .MinHeight(32)
            .Padding(10, 5)
            .Ref(detailFocusRef)
            .AutomationId("BtnDetailArchive")
            .AutomationName(archiveLabel)
            .ToolTip(archiveTooltip);

        var moreButton = Button(
                Icon(FontIcon(Glyphs.More, fontSize: 16)),
                onClick: null)
            .SubtleButton()
            .MinWidth(32)
            .MinHeight(32)
            .Padding(8, 5)
            .WithFlyout(MenuItems(ThreadActions.BuildOverflowMenu(thread, onToggleMute)))
            .AutomationId("BtnDetailMoreActions")
            .AutomationName("More actions")
            .ToolTip("More actions");

        return Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            titleBlock.Margin(0, 0, 12, 0).Grid(0, 0),
            HStack(4, archiveButton, moreButton)
                .VAlign(VerticalAlignment.Center)
                .Grid(0, 1));
    }
}
