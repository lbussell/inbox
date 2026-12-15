using Inbox.Models;
using Microsoft.UI.Reactor.Core;
using Windows.ApplicationModel.DataTransfer;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shared;

/// <summary>
/// Shared thread actions (Mute, Copy title, Archive/Restore) used by both the list context menu
/// and the detail pane CommandBar overflow.
/// </summary>
internal static class ThreadActions
{
    public static void CopyText(string text)
    {
        var pkg = new DataPackage();
        pkg.SetText(text);
        Clipboard.SetContent(pkg);
    }

    public static MenuFlyoutItemBase[] BuildContextMenu(
        NotificationThread thread,
        Action<string, bool> onToggleMute,
        Action<string, bool> onToggleArchive)
    {
        var muteItem = MenuItem(
            thread.IsMuted ? "Unmute notifications" : "Mute notifications",
            () => onToggleMute(thread.Id, !thread.IsMuted)) with
        {
            IconElement = FontIcon(thread.IsMuted ? Glyphs.Unmute : Glyphs.Mute, fontSize: 16),
        };

        var copyItem = MenuItem("Copy title", () => CopyText(thread.Title)) with
        {
            IconElement = FontIcon(Glyphs.Copy, fontSize: 16),
        };

        var archiveItem = MenuItem(
            thread.IsArchived ? "Restore to Inbox" : "Archive",
            () => onToggleArchive(thread.Id, !thread.IsArchived)) with
        {
            IconElement = FontIcon(thread.IsArchived ? Glyphs.Restore : Glyphs.Archive, fontSize: 16),
        };

        return [muteItem, copyItem, MenuSeparator(), archiveItem];
    }

    public static MenuFlyoutItemBase[] BuildOverflowMenu(
        NotificationThread thread,
        Action<string, bool> onToggleMute)
    {
        return
        [
            MenuItem(
                thread.IsMuted ? "Unmute notifications" : "Mute notifications",
                () => onToggleMute(thread.Id, !thread.IsMuted)) with
            {
                IconElement = FontIcon(thread.IsMuted ? Glyphs.Unmute : Glyphs.Mute, fontSize: 16),
            },
            MenuItem("Copy title", () => CopyText(thread.Title)) with
            {
                IconElement = FontIcon(Glyphs.Copy, fontSize: 16),
            },
        ];
    }
}
