using System.Globalization;
using Inbox.Models;
using Inbox.State;
using Microsoft.UI.Reactor.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shared;

internal static class ThreadActions
{
    public static void CopyText(string text, Action<string?> onError)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception)
        {
            onError("Couldn’t copy to the clipboard. Please try again.");
        }
    }

    public static void Open(NotificationThread thread, Action<string?> onError) => Open(thread.Url, onError);

    public static async void Open(Uri url, Action<string?> onError)
    {
        try
        {
            if (await Launcher.LaunchUriAsync(url)) return;
        }
        catch (Exception) { }
        onError("Couldn’t open the browser. Copy the link and open it manually.");
    }

    public static MenuFlyoutItemBase[] BuildMenu(NotificationThread thread, InboxActions actions,
        bool includeMoves = true)
    {
        var items = new List<MenuFlyoutItemBase>
        {
            MenuItem("Open in browser", () => Open(thread, actions.ReportError)) with
            {
                IconElement = FontIcon(Glyphs.Open, fontSize: 16),
            },
            MenuItem(thread.Kind == ThreadKind.Issue ? "Copy issue number" : "Copy PR number",
                () => CopyText(thread.Number.ToString(CultureInfo.InvariantCulture), actions.ReportError)) with
            {
                IconElement = FontIcon(Glyphs.Copy, fontSize: 16),
            },
            MenuItem("Copy link", () => CopyText(thread.Url.AbsoluteUri, actions.ReportError)) with
            {
                IconElement = FontIcon(Glyphs.Link, fontSize: 16),
            },
            MenuItem("Copy title", () => CopyText(thread.Title, actions.ReportError)),
        };

        if (includeMoves && thread.Section != InboxSection.Done)
        {
            items.Add(MenuSeparator());
            if (thread.Section == InboxSection.Inbox)
                items.Add(MenuItem("Mark as read", () => actions.Move(thread, InboxSection.Read)) with
                {
                    IconElement = FontIcon(Glyphs.Check, fontSize: 16),
                });
            items.Add(MenuItem("Mark as done", () => actions.Move(thread, InboxSection.Done)) with
            {
                IconElement = FontIcon(Glyphs.Done, fontSize: 16),
            });
        }
        return items.ToArray();
    }
}
