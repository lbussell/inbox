using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

/// <summary>
/// Thread title and built-in WinUI CommandBar (Archive/Restore primary, Mute & Copy title secondary).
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
        var archiveBtn = AppBarButton(
            archiveLabel,
            () => onToggleArchive(thread.Id, !thread.IsArchived)) with
        {
            IconElement = FontIcon(thread.IsArchived ? Glyphs.Restore : Glyphs.Archive, fontSize: 16),
            Description = thread.IsArchived ? "Restore to Inbox" : "Archive (Delete)",
            KeyboardAccelerators = thread.IsArchived
                ? null
                : [Accelerator(VirtualKey.Delete, VirtualKeyModifiers.None)],
        };

        var commandBar = (CommandBar(
                primaryCommands: [archiveBtn],
                secondaryCommands: ThreadActions.BuildSecondaryCommands(thread, onToggleMute)) with
            {
                DefaultLabelPosition = CommandBarDefaultLabelPosition.Right,
            })
            .Background(Theme.Ref("Transparent"))
            .VAlign(VerticalAlignment.Center)
            .Ref(detailFocusRef)
            .AutomationId("DetailCommandBar")
            .AutomationName("Thread actions");

        return Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            titleBlock.Margin(0, 0, 12, 0).Grid(0, 0),
            commandBar.Grid(0, 1));
    }
}
