using System.Text;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shared;

internal static class InboxTheme
{
    public static CornerRadius ControlCornerRadius => ThemeResource.CornerRadius("ControlCornerRadius");
    public static CornerRadius OverlayCornerRadius => ThemeResource.CornerRadius("OverlayCornerRadius");

    public static ThemeRef Open => Theme.Ref("GitHubOpenBrush");
    public static ThemeRef Merged => Theme.Ref("GitHubMergedBrush");
    public static ThemeRef Closed => Theme.Ref("GitHubClosedBrush");
    public static ThemeRef Muted => Theme.Ref("GitHubMutedBrush");

    // Match Primer's foreground tokens in light/dark themes. Use the system's
    // text color in contrast themes and preserve the different icon shapes.
    public static void Register()
    {
        (string Key, string Light, string Dark)[] colors =
        [
            ("GitHubOpenBrush", "#1A7F37", "#3FB950"),
            ("GitHubMergedBrush", "#8250DF", "#AB7DF8"),
            ("GitHubClosedBrush", "#CF222E", "#F85149"),
            ("GitHubMutedBrush", "#59636E", "#9198A1"),
        ];
        var sb = new StringBuilder("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ResourceDictionary.ThemeDictionaries>
            """);
        foreach (var theme in new[] { "Light", "Dark", "HighContrast" })
        {
            sb.Append($"<ResourceDictionary x:Key=\"{theme}\">");
            foreach (var (key, light, dark) in colors)
            {
                var color = theme switch
                {
                    "Light" => light,
                    "Dark" => dark,
                    _ => "{ThemeResource SystemColorWindowTextColor}",
                };
                sb.Append($"<SolidColorBrush x:Key=\"{key}\" Color=\"{color}\" />");
            }
            sb.Append("</ResourceDictionary>");
        }
        sb.Append("</ResourceDictionary.ThemeDictionaries></ResourceDictionary>");
        Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(sb.ToString()));
    }

    public static TextBlockElement SecondaryCaption(string text) => Caption(text).Foreground(Theme.SecondaryText);

    public static Element UnreadLabel(string text) =>
        Grid(columns: [GridSize.Auto], rows: [GridSize.Auto],
            Border(Empty()).Background(Theme.Accent).Opacity(0.12).CornerRadius(4).Grid(0, 0),
            Caption(text).SemiBold().Foreground(Theme.AccentText).Margin(6, 1).Grid(0, 0))
            .VAlign(VerticalAlignment.Center);

    public static Element Glyph(string glyph, double size, ThemeRef foreground) =>
        TextBlock(glyph).FontSize(size).FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets")
            .Foreground(foreground).AccessibilityView(AccessibilityView.Raw);

    private static void OnTrimmedChanged(TextBlock tb, IsTextTrimmedChangedEventArgs _) =>
        ToolTipService.SetToolTip(tb, tb.IsTextTrimmed ? tb.Text : null);

    public static TextBlockElement WithTrimmedToolTip(this TextBlockElement element) =>
        element.OnMount(el =>
        {
            if (el is TextBlock tb)
            {
                tb.IsTextTrimmedChanged -= OnTrimmedChanged;
                tb.IsTextTrimmedChanged += OnTrimmedChanged;
                ToolTipService.SetToolTip(tb, tb.IsTextTrimmed ? tb.Text : null);
            }
        }).OnUnmount(el =>
        {
            if (el is TextBlock tb)
            {
                tb.IsTextTrimmedChanged -= OnTrimmedChanged;
                ToolTipService.SetToolTip(tb, null);
            }
        });
}
