using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal static class GitHubLinks
{
    internal readonly record struct Part(string Text, Uri? Url = null, string? Name = null,
        bool Strong = false, bool Code = false, bool Muted = false, string? Tip = null);

    // Metadata uses ordinary text colors. In Markdown prose we leave WinUI's
    // link color and underline intact, including for @mentions and #numbers.
    public static TextBlockElement Metadata(params Part[] parts) =>
        Body("").TextWrapping(TextWrapping.Wrap)
            .Set(text =>
            {
                if (text.Tag is Part[] old && parts.SequenceEqual(old)) return;
                text.Tag = parts;
                SetInlines(text, null);
            })
            .OnMount(text => text.ActualThemeChanged += SetInlines)
            .OnUnmount(text => text.ActualThemeChanged -= SetInlines);

    private static void SetInlines(FrameworkElement element, object? _)
    {
        if (element is not TextBlock text || text.Tag is not Part[] parts) return;
        var dark = element.ActualTheme == ElementTheme.Dark;
        text.Inlines.Clear();
        foreach (var part in parts)
        {
            var tint = part.Muted ? InboxTheme.Muted : Theme.PrimaryText;
            var foreground = ThemeRef.Resolve(tint.ResourceKey, dark) as Brush;
            var run = new Run { Text = part.Text, Foreground = foreground };
            if (part.Strong) run.FontWeight = FontWeights.SemiBold;
            if (part.Code)
            {
                run.FontFamily = new FontFamily("Cascadia Mono, Consolas");
                run.FontSize = 12;
            }
            if (part.Url == null)
            {
                text.Inlines.Add(run);
                continue;
            }

            var link = new Hyperlink { NavigateUri = part.Url, UnderlineStyle = UnderlineStyle.None, Foreground = foreground };
            link.Inlines.Add(run);
            AutomationProperties.SetName(link, part.Name ?? part.Text);
            ToolTipService.SetToolTip(link, part.Tip ?? part.Url.AbsoluteUri);
            text.Inlines.Add(link);
        }
    }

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
            .AutomationName($"Open {actor} on GitHub").ToolTip(profile.AbsoluteUri);
    }
}
