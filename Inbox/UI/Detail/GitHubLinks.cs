using System.Runtime.CompilerServices;
using Inbox.UI.Shared;
using Microsoft.UI.Input;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI.Text;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal static class GitHubLinks
{
    // Reactor creates standard Buttons for rich content. Set WinUI's
    // element-local cursor and clear it before the button can be reused.
    private static readonly InputSystemCursor Hand = InputSystemCursor.Create(InputSystemCursorShape.Hand);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_ProtectedCursor")]
    private static extern void SetCursor(UIElement element, InputCursor? cursor);

    public static ButtonElement BrowserLink(this ButtonElement button) =>
        button.Set(element => SetCursor(element, Hand))
            .OnUnmount(element => SetCursor(element, null));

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
                var slash = code ? label.LastIndexOf('/') : -1;
                if (slash > 0)
                {
                    if (button.Content is not PathLabel path || path.Path != label)
                        button.Content = new PathLabel(label, slash);
                }
                else if (button.Content is not TextBlock content || content.Text != label)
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
        var decoration = visible ? TextDecorations.Underline : TextDecorations.None;
        if (sender is ContentControl { Content: TextBlock text }) text.TextDecorations = decoration;
        if (sender is ContentControl { Content: PathLabel path }) path.Underline(decoration);
    }

    // Keep one focusable link. Measure the filename first, then give the
    // directory whatever remains so the ellipsis falls inside the path.
    private sealed partial class PathLabel : Panel
    {
        public string Path { get; }
        private readonly TextBlock _folder;
        private readonly TextBlock _separator = new() { Text = "/" };
        private readonly TextBlock _file;

        public PathLabel(string path, int slash)
        {
            Path = path;
            _folder = new TextBlock { Text = path[..slash], TextTrimming = TextTrimming.CharacterEllipsis };
            _file = new TextBlock { Text = path[(slash + 1)..], TextTrimming = TextTrimming.CharacterEllipsis };
            Children.Add(_folder);
            Children.Add(_separator);
            Children.Add(_file);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            _file.Measure(availableSize);
            _separator.Measure(availableSize);
            var remaining = availableSize.Width - _file.DesiredSize.Width - _separator.DesiredSize.Width;
            _folder.Measure(new Size(Math.Max(0, remaining), availableSize.Height));
            return new Size(Math.Min(availableSize.Width,
                _folder.DesiredSize.Width + _separator.DesiredSize.Width + _file.DesiredSize.Width), _file.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var slash = _separator.DesiredSize.Width;
            var folder = finalSize.Width - _file.DesiredSize.Width - slash;
            // Drop the entire prefix when even an ellipsis and slash won't fit.
            var showFolder = folder >= slash;
            _folder.Opacity = _separator.Opacity = showFolder ? 1 : 0;
            _folder.Arrange(new Rect(0, 0, Math.Max(0, folder), finalSize.Height));
            _separator.Arrange(new Rect(Math.Max(0, folder), 0, slash, finalSize.Height));
            var start = showFolder ? folder + slash : 0;
            _file.Arrange(new Rect(start, 0, finalSize.Width - start, finalSize.Height));
            return finalSize;
        }

        public void Underline(TextDecorations decoration) =>
            _folder.TextDecorations = _separator.TextDecorations = _file.TextDecorations = decoration;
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
            .BrowserLink().SubtleButton().Padding(0).BorderThickness(0).CornerRadius(radius)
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
