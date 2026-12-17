using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI.Text;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal static class GitHubLinks
{
    // Give links and plain text the same line box, including the hit-area inset.
    // Cascadia's figures sit one pixel below Segoe's at body size. Transfer
    // that inset to the bottom so the link's total height stays unchanged.
    private static Thickness MetadataPadding(bool code) =>
        code ? new Thickness(0, 2, 0, 4) : new Thickness(0, 3, 0, 3);

    public static TextBlockElement Caption(string text) =>
        InboxTheme.SecondaryBody(text).Padding(MetadataPadding(false));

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
                .Padding(MetadataPadding(code));
        }

        var link = HyperlinkButton(label, onClick: () => ThreadActions.Open(target, onError))
            .MinHeight(0).Padding(MetadataPadding(code)).BorderThickness(0)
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
        // Transparent GitHub avatars need an opaque surface, especially in dark
        // mode. PersonPicture draws initials behind transparent image pixels.
        var radius = size / 2;
        var face = Component<AvatarFace, (string, Uri?, double)>((actor, avatar, size));
        var picture = Grid(columns: [GridSize.Star(1)], rows: [GridSize.Star(1)],
                face.Grid(0, 0),
                Border(Empty()).CornerRadius(radius).WithBorder(Theme.SecondaryText, 1).Grid(0, 0))
            .Size(size, size).AccessibilityHidden();
        if (profile == null) return picture;
        // The adjacent name supplies the keyboard link to the same profile.
        return Button(picture, () => ThreadActions.Open(profile, onError))
            .SubtleButton().Padding(0).BorderThickness(0).CornerRadius(radius)
            .MinWidth(0).MinHeight(0).Size(size, size).IsTabStop(false)
            .OnPointerEntered((button, _) => HighlightAvatar(button, true))
            .OnPointerExited((button, _) => HighlightAvatar(button, false))
            .OnPointerCanceled((button, _) => HighlightAvatar(button, false))
            .AutomationName($"Open {actor} on GitHub").ToolTip(profile.AbsoluteUri);
    }

    private static void HighlightAvatar(object sender, bool hovered)
    {
        if (sender is Button { Content: Grid grid } && grid.Children.LastOrDefault() is Border ring)
            ring.BorderThickness = new Thickness(hovered ? 2 : 1);
    }
}

internal sealed class AvatarFace : Component<(string Actor, Uri? Avatar, double Size)>
{
    public override Element Render()
    {
        var (actor, avatar, size) = Props;
        var (failed, setFailed) = UseState<Uri?>(null);
        var brush = UseMemo(() => avatar == null ? null :
            new ImageBrush { ImageSource = new BitmapImage(avatar), Stretch = Stretch.UniformToFill }, avatar);
        UseEffect(() =>
        {
            if (brush == null) return () => { };
            void Failed(object sender, ExceptionRoutedEventArgs args) => setFailed(avatar);
            brush.ImageFailed += Failed;
            return () => brush.ImageFailed -= Failed;
        }, brush);
        if (brush == null || failed == avatar)
            return (PersonPicture() with { DisplayName = actor }).Size(size, size);
        return Border(Border(Empty()).CornerRadius(size / 2).Background(brush))
            .Background(InboxTheme.AvatarSurface).CornerRadius(size / 2).Size(size, size);
    }
}
