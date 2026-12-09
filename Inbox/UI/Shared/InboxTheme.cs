using System.Text;
using Inbox.Models;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shared;

/// <summary>
/// Semantic source palette, icon helpers, and Fluent 2 typography/tooltip utilities.
/// </summary>
internal static class InboxTheme
{
    private static bool s_registered;
    private static FontFamily? s_symbolFontFamily;

    private static FontFamily GetSymbolFontFamily()
    {
        if (s_symbolFontFamily is not null)
        {
            return s_symbolFontFamily;
        }

        if (Application.Current?.Resources.TryGetValue("SymbolThemeFontFamily", out var resource) == true &&
            resource is FontFamily fontFamily)
        {
            s_symbolFontFamily = fontFamily;
            return fontFamily;
        }

        s_symbolFontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        return s_symbolFontFamily;
    }

    private static readonly NotificationSource[] s_canonicalSourceOrder =
    [
        NotificationSource.GitHub,
        NotificationSource.Teams,
        NotificationSource.Email,
        NotificationSource.Calendar,
        NotificationSource.SharePoint,
    ];

    private static readonly (string Key, string Light, string Dark, string HighContrast)[] s_palette =
    [
        ("InboxTeamsSourceForegroundBrush", "#4F52B2", "#A6A9FF", "SystemColorWindowTextColor"),
        ("InboxTeamsSourceBackgroundBrush", "#E9EBFB", "#2A2B45", "SystemColorWindowColor"),
        ("InboxEmailSourceForegroundBrush", "#005A9E", "#70BDFF", "SystemColorWindowTextColor"),
        ("InboxEmailSourceBackgroundBrush", "#E3F0FC", "#1D3247", "SystemColorWindowColor"),
        ("InboxGitHubSourceForegroundBrush", "#24292F", "#E6EDF3", "SystemColorWindowTextColor"),
        ("InboxGitHubSourceBackgroundBrush", "#EAECEF", "#33383F", "SystemColorWindowColor"),
        ("InboxCalendarSourceForegroundBrush", "#B34700", "#FFA673", "SystemColorWindowTextColor"),
        ("InboxCalendarSourceBackgroundBrush", "#FCECE2", "#3F291D", "SystemColorWindowColor"),
        ("InboxSharePointSourceForegroundBrush", "#036D70", "#56D4D8", "SystemColorWindowTextColor"),
        ("InboxSharePointSourceBackgroundBrush", "#E0F3F3", "#1B393B", "SystemColorWindowColor"),
        ("InboxChipBorderBrush", "Transparent", "Transparent", "SystemColorWindowTextColor"),
    ];

    public static ThemeRef ChipBorder => Theme.Ref("InboxChipBorderBrush");

    public static CornerRadius ControlCornerRadius => ThemeResource.CornerRadius("ControlCornerRadius");

    public static CornerRadius OverlayCornerRadius => ThemeResource.CornerRadius("OverlayCornerRadius");

    /// <summary>
    /// Registers custom semantic source brushes once at startup using ThemeDictionaries so Light,
    /// Dark, and High Contrast switches resolve dynamically.
    /// </summary>
    public static void Register()
    {
        if (s_registered || Application.Current is null)
        {
            return;
        }

        var sb = new StringBuilder();
        sb.Append("""
            <ResourceDictionary
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Light">
            """);
        foreach (var (key, light, _, _) in s_palette)
        {
            sb.Append($"<SolidColorBrush x:Key=\"{key}\" Color=\"{light}\" />");
        }
        sb.Append("</ResourceDictionary><ResourceDictionary x:Key=\"Dark\">");
        foreach (var (key, _, dark, _) in s_palette)
        {
            sb.Append($"<SolidColorBrush x:Key=\"{key}\" Color=\"{dark}\" />");
        }
        sb.Append("</ResourceDictionary><ResourceDictionary x:Key=\"HighContrast\">");
        foreach (var (key, _, _, hc) in s_palette)
        {
            sb.Append($"<SolidColorBrush x:Key=\"{key}\" Color=\"{{ThemeResource {hc}}}\" />");
        }
        sb.Append("</ResourceDictionary></ResourceDictionary.ThemeDictionaries></ResourceDictionary>");

        if (XamlReader.Load(sb.ToString()) is ResourceDictionary dict)
        {
            Application.Current.Resources.MergedDictionaries.Add(dict);
            s_registered = true;
        }
    }

    public static TextBlockElement SecondaryCaption(string text) =>
        Caption(text).Foreground(Theme.SecondaryText);

    public static TextBlockElement Glyph(string glyph, double fontSize = 14, ThemeRef? foreground = null)
    {
        var el = TextBlock(glyph)
            .FontFamily(GetSymbolFontFamily())
            .FontSize(fontSize)
            .VAlign(VerticalAlignment.Center)
            .HAlign(HorizontalAlignment.Center)
            .AccessibilityView(AccessibilityView.Raw)
            .Set(tb => tb.IsTextScaleFactorEnabled = false);

        return foreground is { } fg ? el.Foreground(fg) : el;
    }

    public static Element SourceIcon(NotificationSource source, double size = 16)
    {
        if (source == NotificationSource.GitHub)
        {
            return Viewbox(
                Icon(PathIcon(Glyphs.GitHubPullRequestPath))
                    .Size(16, 16))
                .Size(size, size)
                .AccessibilityView(AccessibilityView.Raw)
                .Center();
        }

        return Glyph(GetGlyph(source), size, GetAccentForeground(source));
    }

    public static Element EventSourceBadge(NotificationSource source) =>
        Border(SourceIcon(source, 16))
            .Size(32, 32)
            .CornerRadius(16)
            .Background(GetBadgeBackground(source))
            .WithBorder(ChipBorder, 1)
            .HAlign(HorizontalAlignment.Center)
            .ToolTip(GetDisplayName(source));

    public static NotificationSource[] OrderSources(IEnumerable<NotificationSource> sources)
    {
        var set = new HashSet<NotificationSource>(sources);
        return s_canonicalSourceOrder.Where(set.Contains).ToArray();
    }

    public static string GetDisplayName(NotificationSource source) => source switch
    {
        NotificationSource.Email => "Email",
        NotificationSource.GitHub => "GitHub",
        NotificationSource.Teams => "Teams",
        NotificationSource.Calendar => "Calendar",
        NotificationSource.SharePoint => "SharePoint",
        _ => source.ToString(),
    };

    public static string GetGlyph(NotificationSource source) => source switch
    {
        NotificationSource.Email => Glyphs.Email,
        NotificationSource.GitHub => Glyphs.GitHub,
        NotificationSource.Teams => Glyphs.Teams,
        NotificationSource.Calendar => Glyphs.Calendar,
        NotificationSource.SharePoint => Glyphs.SharePoint,
        _ => Glyphs.Inbox,
    };

    public static ThemeRef GetAccentForeground(NotificationSource source) => source switch
    {
        NotificationSource.Teams => Theme.Ref("InboxTeamsSourceForegroundBrush"),
        NotificationSource.Email => Theme.Ref("InboxEmailSourceForegroundBrush"),
        NotificationSource.GitHub => Theme.Ref("InboxGitHubSourceForegroundBrush"),
        NotificationSource.Calendar => Theme.Ref("InboxCalendarSourceForegroundBrush"),
        NotificationSource.SharePoint => Theme.Ref("InboxSharePointSourceForegroundBrush"),
        _ => Theme.PrimaryText,
    };

    public static ThemeRef GetBadgeBackground(NotificationSource source) => source switch
    {
        NotificationSource.Teams => Theme.Ref("InboxTeamsSourceBackgroundBrush"),
        NotificationSource.Email => Theme.Ref("InboxEmailSourceBackgroundBrush"),
        NotificationSource.GitHub => Theme.Ref("InboxGitHubSourceBackgroundBrush"),
        NotificationSource.Calendar => Theme.Ref("InboxCalendarSourceBackgroundBrush"),
        NotificationSource.SharePoint => Theme.Ref("InboxSharePointSourceBackgroundBrush"),
        _ => Theme.SubtleFill,
    };

    /// <summary>
    /// Creates an inline Run bound to TextFillColorSecondaryBrush via live ThemeResource so
    /// actor + action headlines wrap naturally and re-theme automatically across Light/Dark/HC
    /// (Reactor's RichTextRun.Foreground accepts Brush/string only, not ThemeRef).
    /// </summary>
    public static Inline CreateSecondaryRunSpan(string text)
    {
        var escaped = System.Security.SecurityElement.Escape(text) ?? "";
        var xaml =
            $"<Span xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\">" +
            $"<Run Foreground=\"{{ThemeResource TextFillColorSecondaryBrush}}\" xml:space=\"preserve\">{escaped}</Run>" +
            $"</Span>";
        if (XamlReader.Load(xaml) is Span span)
        {
            return span;
        }

        return new Run { Text = text };
    }

    private static void OnTextBlockTrimmedChanged(TextBlock tb, IsTextTrimmedChangedEventArgs _) =>
        ToolTipService.SetToolTip(tb, tb.IsTextTrimmed ? tb.Text : null);

    /// <summary>
    /// Shows a tooltip on a TextBlock only when its text is actually trimmed, cleanly unsubscribing
    /// on unmount so pooled TextBlock instances never accumulate duplicate handlers.
    /// </summary>
    public static TextBlockElement WithTrimmedToolTip(this TextBlockElement element) =>
        element
            .OnMount(el =>
            {
                if (el is TextBlock tb)
                {
                    tb.IsTextTrimmedChanged -= OnTextBlockTrimmedChanged;
                    tb.IsTextTrimmedChanged += OnTextBlockTrimmedChanged;
                    ToolTipService.SetToolTip(tb, tb.IsTextTrimmed ? tb.Text : null);
                }
            })
            .OnUnmount(el =>
            {
                if (el is TextBlock tb)
                {
                    tb.IsTextTrimmedChanged -= OnTextBlockTrimmedChanged;
                    ToolTipService.SetToolTip(tb, null);
                }
            });
}
