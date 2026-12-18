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
    public static TextBlockElement Caption(string text) => InboxTheme.SecondaryBody(text).Padding(0, 3);

    public static Element Metadata(string label, Uri? target, string name, bool strong = false, bool code = false)
    {
        TextBlockElement Part(string value)
        {
            var text = Body(value).TextWrapping(TextWrapping.NoWrap).TextTrimming(TextTrimming.CharacterEllipsis);
            if (strong) text = text.SemiBold();
            if (code) text = text.FontFamily(InboxTheme.Monospace);
            return target == null ? text : text.UnderlineOnHover();
        }

        if (target == null) return Part(label).WithTrimmedToolTip().Padding(0, 3);

        // Let the folder use the space left after the filename. Keep one
        // hyperlink, one tab stop and the full path in its accessible name.
        var slash = code ? label.LastIndexOf('/') : -1;
        Element content = slash > 0
            ? Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
                Part(label[..slash]).Grid(0, 0), Part(label[slash..]).Grid(0, 1))
                .HAlign(HorizontalAlignment.Left)
            : Part(label);

        return BrowserLink.To(content, target).MinHeight(0).Padding(0, 3).BorderThickness(0)
            .HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Center)
            .AutomationName(name).ToolTip(code ? label : target.AbsoluteUri);
    }

    public static TextBlockElement UnderlineOnHover(this TextBlockElement text) =>
        text.OnPointerEntered((sender, _) => ((TextBlock)sender).TextDecorations = TextDecorations.Underline)
            .OnPointerExited((sender, _) => ((TextBlock)sender).TextDecorations = TextDecorations.None)
            .OnPointerCanceled((sender, _) => ((TextBlock)sender).TextDecorations = TextDecorations.None);

    // Keep WinUI's link color and underline for links in user-written Markdown.
    public static Hyperlink Prose(string text, Uri target)
    {
        var link = new Hyperlink { NavigateUri = target };
        link.Inlines.Add(new Run { Text = text });
        AutomationProperties.SetName(link, $"Open {text} on GitHub");
        ToolTipService.SetToolTip(link, target.AbsoluteUri);
        return link;
    }

    public static Element Avatar(string actor, Uri? avatar, double size, Uri? profile, bool standalone = false)
    {
        // Transparent GitHub avatars need an opaque surface, especially in dark
        // mode. PersonPicture draws initials behind transparent image pixels.
        var face = Component<AvatarFace, (string, Uri?, double)>((actor, avatar, size));
        // Overlay the stroke so small co-author pictures keep their full diameter.
        var framed = Grid(columns: [GridSize.Star(1)], rows: [GridSize.Star(1)],
            face.Grid(0, 0),
            Border(Empty()).CornerRadius(size / 2).WithBorder(Theme.CardStroke, 1).Grid(0, 0));
        var picture = Border(framed).Background(InboxTheme.AvatarSurface).CornerRadius(size / 2)
            .Size(size, size).WithCardElevation().AccessibilityHidden();
        if (profile == null) return picture.ToolTip(actor);
        // Most avatars have an adjacent author link. A commit's avatar is
        // the only profile link, so it needs its own keyboard stop and name.
        var target = standalone ? Math.Max(24, size) : size;
        return BrowserLink.To(picture, profile).Padding(0).BorderThickness(0).CornerRadius(target / 2)
            .MinWidth(0).MinHeight(0).Size(target, target).IsTabStop(standalone)
            .AutomationName($"Open {actor} on GitHub").ToolTip(standalone ? actor : profile.AbsoluteUri);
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
        return Border(Empty()).CornerRadius(size / 2).Background(brush);
    }
}
