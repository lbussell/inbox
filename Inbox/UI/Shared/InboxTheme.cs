using System.Text;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shared;

internal static class InboxTheme
{
    public const string Monospace = "Cascadia Mono, Consolas";
    public static CornerRadius ControlCornerRadius => ThemeResource.CornerRadius("ControlCornerRadius");
    public static CornerRadius OverlayCornerRadius => ThemeResource.CornerRadius("OverlayCornerRadius");

    public static ThemeRef Open => Theme.Ref("GitHubOpenBrush");
    public static ThemeRef Merged => Theme.Ref("GitHubMergedBrush");
    public static ThemeRef Closed => Theme.Ref("GitHubClosedBrush");
    public static ThemeRef Muted => Theme.Ref("GitHubMutedBrush");
    public static ThemeRef OnState => Theme.Ref("GitHubOnStateBrush");
    public static ThemeRef AvatarSurface => Theme.Ref("GitHubAvatarSurfaceBrush");

    // Reserve GitHub colors for subject states. Other surfaces use WinUI theme
    // resources, including the card, branch, timeline and selection colors.
    public static void Register()
    {
        (string Key, string Light, string Dark, bool Background)[] colors =
        [
            ("GitHubOpenBrush", "#116329", "#56D364", false),
            ("GitHubMergedBrush", "#6639BA", "#BC8CFF", false),
            ("GitHubClosedBrush", "#B62324", "#FF7B72", false),
            ("GitHubMutedBrush", "#424A53", "#C9D1D9", false),
            ("GitHubOnStateBrush", "#FFFFFF", "#FFFFFF", false),
            ("GitHubAvatarSurfaceBrush", "#FFFFFF", "#FFFFFF", true),
            ("GitHubOpenStateBrush", "#1A7F37", "#1A7F37", true),
            ("GitHubClosedStateBrush", "#CF222E", "#CF222E", true),
            ("GitHubMergedStateBrush", "#7641D0", "#7641D0", true),
            ("GitHubNeutralStateBrush", "#59636E", "#59636E", true),
        ];
        var sb = new StringBuilder("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ResourceDictionary.ThemeDictionaries>
            """);
        foreach (var theme in new[] { "Light", "Dark", "HighContrast" })
        {
            sb.Append($"<ResourceDictionary x:Key=\"{theme}\">");
            foreach (var (key, light, dark, background) in colors)
            {
                var color = theme switch
                {
                    "Light" => light,
                    "Dark" => dark,
                    _ => background ? "{ThemeResource SystemColorWindowColor}" : "{ThemeResource SystemColorWindowTextColor}",
                };
                sb.Append($"<SolidColorBrush x:Key=\"{key}\" Color=\"{color}\" />");
            }
            sb.Append("</ResourceDictionary>");
        }
        sb.Append("</ResourceDictionary.ThemeDictionaries></ResourceDictionary>");
        Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(sb.ToString()));
    }

    public static TextBlockElement SecondaryBody(string text) => Body(text).Foreground(Theme.SecondaryText);

    public static BorderElement WithCardElevation(this BorderElement surface) =>
        surface.Translation(0, 0, 4).Set(border => border.Shadow ??= new ThemeShadow());

    public static Element NewLabel() =>
        Body("New").SemiBold().Foreground(Theme.AccentText)
            .VAlign(VerticalAlignment.Center).ToolTip("You haven’t marked this conversation as read");

    public static Element Glyph(string glyph, double size, ThemeRef foreground) =>
        TextBlock(glyph).FontSize(size).FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets")
            .Foreground(foreground).AccessibilityView(AccessibilityView.Raw);

    private static void OnTrimmedChanged(TextBlock tb, IsTextTrimmedChangedEventArgs _) =>
        ToolTipService.SetToolTip(tb, tb.IsTextTrimmed ? tb.Text : null);

    // Compose with any existing theme hooks, such as the failed-check color
    // on a preview. Replacing those hooks leaves stale colors after a theme switch.
    public static TextBlockElement WithTrimmedToolTip(this TextBlockElement element) =>
        element.OnMountAdd(el =>
        {
            if (el is TextBlock tb)
            {
                tb.IsTextTrimmedChanged -= OnTrimmedChanged;
                tb.IsTextTrimmedChanged += OnTrimmedChanged;
                ToolTipService.SetToolTip(tb, tb.IsTextTrimmed ? tb.Text : null);
            }
        }).OnUnmountAdd(el =>
        {
            if (el is TextBlock tb)
            {
                tb.IsTextTrimmedChanged -= OnTrimmedChanged;
                ToolTipService.SetToolTip(tb, null);
            }
        });
}
