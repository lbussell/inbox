using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Windows.UI.Text;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal static class GitHubLinks
{
    // Each link is its own content-sized control. An inline Hyperlink at the
    // end of a stretched TextBlock also responds in the empty space after it.
    public static Element Metadata(string label, Uri? target, string name, Action<string?> onError,
        bool strong = false, bool code = false)
    {
        if (target == null)
        {
            var plain = strong ? Body(label).SemiBold() : Body(label);
            if (code) plain = plain.FontFamily(InboxTheme.Monospace);
            return plain.TextTrimming(TextTrimming.CharacterEllipsis).WithTrimmedToolTip()
                .VAlign(VerticalAlignment.Center);
        }

        var link = HyperlinkButton(label, onClick: () => ThreadActions.Open(target, onError))
            .MinHeight(24).Padding(0).BorderThickness(0)
            .HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Center)
            .Foreground(Theme.PrimaryText)
            .Resources(r => r
                .Set("HyperlinkButtonForegroundPointerOver", Theme.PrimaryText)
                .Set("HyperlinkButtonForegroundPressed", Theme.SecondaryText))
            .AutomationName(name).ToolTip(code ? label : target.AbsoluteUri)
            .Set(button =>
            {
                if (button.Content is not TextBlock content || content.Text != label)
                    button.Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
            })
            .UnderlineOnHover();
        if (strong) link = link.FontWeight(Microsoft.UI.Text.FontWeights.SemiBold);
        if (code) link = link.FontFamily(InboxTheme.Monospace);
        return link;
    }

    public static T UnderlineOnHover<T>(this T control) where T : Element =>
        control.OnPointerEntered((sender, _) => Underline(sender, true))
            .OnPointerExited((sender, _) => Underline(sender, false))
            .OnPointerCanceled((sender, _) => Underline(sender, false));

    private static void Underline(object sender, bool visible)
    {
        if (sender is ContentControl { Content: TextBlock text })
            text.TextDecorations = visible ? TextDecorations.Underline : TextDecorations.None;
    }

    // Keep WinUI's link color and underline for links in user-written Markdown.
    public static Hyperlink Prose(string text, Uri target)
    {
        var link = new Hyperlink { NavigateUri = target };
        link.Inlines.Add(new Run { Text = text });
        AutomationProperties.SetName(link, $"Open {text} on GitHub");
        ToolTipService.SetToolTip(link, target.AbsoluteUri);
        return link;
    }

    public static Element Avatar(string actor, Uri? avatar, double size, Uri? profile, Action<string?> onError)
    {
        var picture = (PersonPicture() with { DisplayName = actor, ProfilePicture = avatar?.AbsoluteUri })
            .Size(size, size).AccessibilityHidden();
        if (profile == null) return picture;
        // The adjacent name supplies the keyboard link to the same profile.
        return Button(picture, () => ThreadActions.Open(profile, onError))
            .SubtleButton().Padding(0).BorderThickness(0).CornerRadius(size / 2)
            .MinWidth(0).MinHeight(0).Size(size, size).IsTabStop(false)
            .OnPointerEntered((button, _) => ((Button)button).Opacity = 0.75)
            .OnPointerExited((button, _) => ((Button)button).Opacity = 1)
            .OnPointerCanceled((button, _) => ((Button)button).Opacity = 1)
            .AutomationName($"Open {actor} on GitHub").ToolTip(profile.AbsoluteUri);
    }
}
