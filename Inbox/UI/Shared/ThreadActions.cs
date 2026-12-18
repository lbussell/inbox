using System.Globalization;
using Inbox.Models;
using Inbox.State;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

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

    public static MenuFlyoutItem Command(string label, Action action, string? glyph = null)
    {
        var item = new MenuFlyoutItem { Text = label };
        if (glyph != null) item.Icon = new FontIcon { Glyph = glyph, FontSize = 16 };
        item.Click += (_, _) => action();
        return item;
    }

    public static MenuFlyout Menu(Func<NotificationThread?> current, InboxActions actions, bool includeMoves = true)
    {
        var menu = new MenuFlyout();
        menu.Opening += (_, _) =>
        {
            var items = menu.Items;
            items.Clear();
            if (current() is not { } thread) return;
            var error = actions.ReportError;
            items.Add(Command("Open in browser", () => Open(thread, error), Glyphs.Open));
            items.Add(Command(thread.Kind == ThreadKind.Issue ? "Copy issue number" : "Copy PR number",
                () => CopyText(thread.Number.ToString(CultureInfo.InvariantCulture), error), Glyphs.Copy));
            items.Add(Command("Copy link", () => CopyText(thread.Url.AbsoluteUri, error), Glyphs.Link));
            items.Add(Command("Copy title", () => CopyText(thread.Title, error)));
            if (!includeMoves || thread.Section == InboxSection.Done) return;

            items.Add(new MenuFlyoutSeparator());
            if (thread.Section == InboxSection.Inbox)
                items.Add(Command("Mark as read", () => actions.Move(thread, InboxSection.Read), Glyphs.Check));
            items.Add(Command("Mark as done", () => actions.Move(thread, InboxSection.Done), Glyphs.Done));
        };
        return menu;
    }

    public static MenuFlyout ActivityMenu(ActivityEvent activity, Action<string?> onError)
    {
        var menu = new MenuFlyout();
        if (activity.Url is { } url)
        {
            menu.Items.Add(Command("Open on GitHub", () => Open(url, onError), Glyphs.Open));
            menu.Items.Add(Command("Copy link", () => CopyText(url.AbsoluteUri, onError), Glyphs.Link));
        }
        if (activity.CommitSha is { Length: > 0 } sha)
            menu.Items.Add(Command("Copy full SHA", () => CopyText(sha, onError), Glyphs.Copy));
        menu.Items.Add(Command("Copy message", () =>
            CopyText($"{activity.Actor} {activity.Headline}\n{activity.Body}", onError), Glyphs.Copy));
        return menu;
    }
}
