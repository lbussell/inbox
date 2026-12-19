using System.Globalization;
using Inbox.Models;
using Inbox.State;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using MenuFlyoutItemBase = Microsoft.UI.Reactor.Core.MenuFlyoutItemBase;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shared;

internal static class ThreadActions
{
    public static bool CopyText(string text, Action<string?> onError)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            return true;
        }
        catch (Exception)
        {
            onError("Couldn’t copy to the clipboard. Please try again.");
            return false;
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

    private static MenuFlyoutItemData Command(string label, Action action, string glyph) =>
        MenuItem(label, action) with { IconElement = FontIcon(glyph, fontSize: 16) };

    // Reactor owns the row's flyout. Let the keyboard-focused ListViewItem
    // follow that same flyout when the row is refreshed or recycled.
    public static void BindRowMenu(Control item, ContentControl host)
    {
        item.SetBinding(UIElement.ContextFlyoutProperty, new Binding
        {
            Source = host, Path = new PropertyPath("Content.ContextFlyout"), Mode = BindingMode.OneWay,
        });
    }

    public static MenuFlyoutContentElement Menu(NotificationThread thread, InboxActions actions, bool includeMoves = true)
    {
        var error = actions.ReportError;
        List<MenuFlyoutItemBase> items =
        [
            Command("Open in browser", () => Open(thread, error), Glyphs.Open),
            Command(thread.Kind == ThreadKind.Issue ? "Copy issue number" : "Copy PR number",
                () => CopyText(thread.Number.ToString(CultureInfo.InvariantCulture), error), Glyphs.Copy),
            Command("Copy link", () => CopyText(thread.Url.AbsoluteUri, error), Glyphs.Link),
            MenuItem("Copy title", () => CopyText(thread.Title, error)),
        ];
        if (includeMoves && thread.Section != InboxSection.Done)
        {
            items.Add(MenuSeparator());
            if (thread.Section == InboxSection.Inbox)
                items.Add(Command("Mark as read", () => actions.Move(thread, InboxSection.Read), Glyphs.Check));
            items.Add(Command("Mark as done", () => actions.Move(thread, InboxSection.Done), Glyphs.Done));
        }
        return MenuItems(items.ToArray());
    }

    public static MenuFlyoutContentElement ActivityMenu(ActivityEvent activity, Action<string?> onError)
    {
        List<MenuFlyoutItemBase> items = [];
        if (activity.Url is { } url)
        {
            items.Add(Command("Open on GitHub", () => Open(url, onError), Glyphs.Open));
            items.Add(Command("Copy link", () => CopyText(url.AbsoluteUri, onError), Glyphs.Link));
        }
        if (activity.CommitSha is { Length: > 0 } sha)
            items.Add(Command("Copy full SHA", () => CopyText(sha, onError), Glyphs.Copy));
        items.Add(Command("Copy message", () =>
            CopyText($"{activity.Actor} {activity.Headline}\n{activity.Body}", onError), Glyphs.Copy));
        return MenuItems(items.ToArray());
    }
}
