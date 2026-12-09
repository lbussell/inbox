using System.Globalization;
using Inbox.Models;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI;

/// <summary>
/// Semantic icons, WinUI 3 Fluent 2 Type Ramp and corner-radius helpers, dynamic Light/Dark/HighContrast
/// ThemeDictionaries, and culture-aware time formatting for unified notification sources.
/// </summary>
internal static class SourceVisuals
{
    private static FontFamily? s_symbolFontFamily;
    private static bool s_themeResourcesRegistered;
    private static CornerRadius? s_controlCornerRadius;
    private static CornerRadius? s_overlayCornerRadius;
    private static readonly Dictionary<string, (double FontSize, FontWeight Weight, double LineHeight)> s_typeRampCache = new();

    // Standard Segoe Fluent Icons codepoints (resolved via SymbolThemeFontFamily).
    public const string GlyphMail = "\uE715";
    public const string GlyphChat = "\uE8BD";
    public const string GlyphCalendar = "\uE787";
    public const string GlyphDocument = "\uE8A5";
    public const string GlyphArchive = "\uE7B8";
    public const string GlyphRestore = "\uE7A7";      // Undo / Return to Inbox — distinct from Refresh (\uE72C)
    public const string GlyphMute = "\uE7ED";         // RingerSilent — notification mute
    public const string GlyphUnmute = "\uEA8F";       // Ringer — notification unmute
    public const string GlyphFilter = "\uE71C";
    public const string GlyphRefresh = "\uE72C";
    public const string GlyphSettings = "\uE713";
    public const string GlyphMore = "\uE712";
    public const string GlyphCopy = "\uE8C8";
    public const string GlyphOpen = "\uE8A7";         // OpenInNewWindow
    public const string GlyphDismiss = "\uE711";      // ChromeClose — clear active filter
    public const string GlyphInbox = "\uE715";        // Mail — empty inbox / no selection
    public const string GlyphSearch = "\uE721";

    // Canonical display order so source filter tabs stay consistent across every thread.
    private static readonly NotificationSource[] s_canonicalSourceOrder =
    [
        NotificationSource.GitHub,
        NotificationSource.Teams,
        NotificationSource.Email,
        NotificationSource.Calendar,
        NotificationSource.SharePoint,
    ];

    // Native 16x16 Git Pull Request vector path (coordinates strictly within [1, 15] x [1, 15], zero clipping).
    private const string GitHubPullRequestPath =
        "M3.25 1A2.25 2.25 0 0 0 2.5 5.37v5.26a2.25 2.25 0 1 0 1.5 0V5.37A2.25 2.25 0 0 0 3.25 1Zm0 1.5a.75.75 0 1 1 0 1.5.75.75 0 0 1 0-1.5Zm0 9.5a.75.75 0 1 1 0 1.5.75.75 0 0 1 0-1.5ZM7.97 1.22a.75.75 0 0 1 1.06 1.06L8.31 3h2.19a3 3 0 0 1 3 3v4.63a2.25 2.25 0 1 1-1.5 0V6a1.5 1.5 0 0 0-1.5-1.5H8.31l.72.72a.75.75 0 1 1-1.06 1.06l-2-2a.75.75 0 0 1 0-1.06l2-2ZM12.75 12a.75.75 0 1 0 0 1.5.75.75 0 0 0 0-1.5Z";

    // Semantic ThemeResource keys loaded via XamlReader with Light, Dark, and live HighContrast ThemeDictionaries.
    private const string KeyTeamsFg = "InboxTeamsSourceForegroundBrush";
    private const string KeyTeamsBg = "InboxTeamsSourceBackgroundBrush";
    private const string KeyEmailFg = "InboxEmailSourceForegroundBrush";
    private const string KeyEmailBg = "InboxEmailSourceBackgroundBrush";
    private const string KeyGitHubFg = "InboxGitHubSourceForegroundBrush";
    private const string KeyGitHubBg = "InboxGitHubSourceBackgroundBrush";
    private const string KeyCalendarFg = "InboxCalendarSourceForegroundBrush";
    private const string KeyCalendarBg = "InboxCalendarSourceBackgroundBrush";
    private const string KeySharePointFg = "InboxSharePointSourceForegroundBrush";
    private const string KeySharePointBg = "InboxSharePointSourceBackgroundBrush";
    private const string KeyChipBorder = "InboxChipBorderBrush";

    /// <summary>
    /// Border brush for tinted badges/source nodes: transparent in Light and Dark (sleek Fluent 2 fills),
    /// and SystemColorWindowTextColor in High Contrast so every badge retains crisp visual edges.
    /// </summary>
    public static ThemeRef ChipBorder => Theme.Ref(KeyChipBorder);

    /// <summary>
    /// Registers custom semantic brand brushes using XAML ThemeDictionaries so Light,
    /// Dark, and live High Contrast scheme switches (Aquatic, Desert, Dusk, Night Sky) resolve dynamically.
    /// </summary>
    public static void EnsureThemeResources()
    {
        if (s_themeResourcesRegistered || Application.Current is null)
        {
            return;
        }

        const string themeDictionaryXaml = """
            <ResourceDictionary
                xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <ResourceDictionary.ThemeDictionaries>
                <ResourceDictionary x:Key="Light">
                  <SolidColorBrush x:Key="InboxTeamsSourceForegroundBrush" Color="#4F52B2" />
                  <SolidColorBrush x:Key="InboxTeamsSourceBackgroundBrush" Color="#E9EBFB" />
                  <SolidColorBrush x:Key="InboxEmailSourceForegroundBrush" Color="#005A9E" />
                  <SolidColorBrush x:Key="InboxEmailSourceBackgroundBrush" Color="#E3F0FC" />
                  <SolidColorBrush x:Key="InboxGitHubSourceForegroundBrush" Color="#24292F" />
                  <SolidColorBrush x:Key="InboxGitHubSourceBackgroundBrush" Color="#EAECEF" />
                  <SolidColorBrush x:Key="InboxCalendarSourceForegroundBrush" Color="#B34700" />
                  <SolidColorBrush x:Key="InboxCalendarSourceBackgroundBrush" Color="#FCECE2" />
                  <SolidColorBrush x:Key="InboxSharePointSourceForegroundBrush" Color="#036D70" />
                  <SolidColorBrush x:Key="InboxSharePointSourceBackgroundBrush" Color="#E0F3F3" />
                  <SolidColorBrush x:Key="InboxChipBorderBrush" Color="Transparent" />
                </ResourceDictionary>
                <ResourceDictionary x:Key="Dark">
                  <SolidColorBrush x:Key="InboxTeamsSourceForegroundBrush" Color="#A6A9FF" />
                  <SolidColorBrush x:Key="InboxTeamsSourceBackgroundBrush" Color="#2A2B45" />
                  <SolidColorBrush x:Key="InboxEmailSourceForegroundBrush" Color="#70BDFF" />
                  <SolidColorBrush x:Key="InboxEmailSourceBackgroundBrush" Color="#1D3247" />
                  <SolidColorBrush x:Key="InboxGitHubSourceForegroundBrush" Color="#E6EDF3" />
                  <SolidColorBrush x:Key="InboxGitHubSourceBackgroundBrush" Color="#33383F" />
                  <SolidColorBrush x:Key="InboxCalendarSourceForegroundBrush" Color="#FFA673" />
                  <SolidColorBrush x:Key="InboxCalendarSourceBackgroundBrush" Color="#3F291D" />
                  <SolidColorBrush x:Key="InboxSharePointSourceForegroundBrush" Color="#56D4D8" />
                  <SolidColorBrush x:Key="InboxSharePointSourceBackgroundBrush" Color="#1B393B" />
                  <SolidColorBrush x:Key="InboxChipBorderBrush" Color="Transparent" />
                </ResourceDictionary>
                <ResourceDictionary x:Key="HighContrast">
                  <SolidColorBrush x:Key="InboxTeamsSourceForegroundBrush" Color="{ThemeResource SystemColorWindowTextColor}" />
                  <SolidColorBrush x:Key="InboxTeamsSourceBackgroundBrush" Color="{ThemeResource SystemColorWindowColor}" />
                  <SolidColorBrush x:Key="InboxEmailSourceForegroundBrush" Color="{ThemeResource SystemColorWindowTextColor}" />
                  <SolidColorBrush x:Key="InboxEmailSourceBackgroundBrush" Color="{ThemeResource SystemColorWindowColor}" />
                  <SolidColorBrush x:Key="InboxGitHubSourceForegroundBrush" Color="{ThemeResource SystemColorWindowTextColor}" />
                  <SolidColorBrush x:Key="InboxGitHubSourceBackgroundBrush" Color="{ThemeResource SystemColorWindowColor}" />
                  <SolidColorBrush x:Key="InboxCalendarSourceForegroundBrush" Color="{ThemeResource SystemColorWindowTextColor}" />
                  <SolidColorBrush x:Key="InboxCalendarSourceBackgroundBrush" Color="{ThemeResource SystemColorWindowColor}" />
                  <SolidColorBrush x:Key="InboxSharePointSourceForegroundBrush" Color="{ThemeResource SystemColorWindowTextColor}" />
                  <SolidColorBrush x:Key="InboxSharePointSourceBackgroundBrush" Color="{ThemeResource SystemColorWindowColor}" />
                  <SolidColorBrush x:Key="InboxChipBorderBrush" Color="{ThemeResource SystemColorWindowTextColor}" />
                </ResourceDictionary>
              </ResourceDictionary.ThemeDictionaries>
            </ResourceDictionary>
            """;

        if (XamlReader.Load(themeDictionaryXaml) is ResourceDictionary dict)
        {
            Application.Current.Resources.MergedDictionaries.Add(dict);
            s_themeResourcesRegistered = true;
        }
    }

    // -------------------------------------------------------------------------
    // WinUI 3 Fluent 2 Corner Radius Tokens (resolved from platform resources)
    // -------------------------------------------------------------------------

    public static CornerRadius ControlCornerRadius
    {
        get
        {
            if (s_controlCornerRadius is { } cached) return cached;
            if (Application.Current?.Resources.TryGetValue("ControlCornerRadius", out var val) == true &&
                val is CornerRadius cr)
            {
                s_controlCornerRadius = cr;
                return cr;
            }
            return new CornerRadius(4);
        }
    }

    public static CornerRadius OverlayCornerRadius
    {
        get
        {
            if (s_overlayCornerRadius is { } cached) return cached;
            if (Application.Current?.Resources.TryGetValue("OverlayCornerRadius", out var val) == true &&
                val is CornerRadius cr)
            {
                s_overlayCornerRadius = cr;
                return cr;
            }
            return new CornerRadius(8);
        }
    }

    // -------------------------------------------------------------------------
    // Official WinUI 3 Fluent 2 Type Ramp helpers
    // Reads canonical metrics from the platform TextBlock Styles so Reactor's
    // descriptor properties stay aligned with WinUI 3's official type ramp.
    // -------------------------------------------------------------------------

    private static (double FontSize, FontWeight Weight, double LineHeight) GetPlatformTypeRamp(
        string styleKey,
        double fallbackSize,
        FontWeight fallbackWeight,
        double fallbackLineHeight)
    {
        if (s_typeRampCache.TryGetValue(styleKey, out var cached))
        {
            return cached;
        }

        var size = fallbackSize;
        var weight = fallbackWeight;
        var lineHeight = fallbackLineHeight;
        var sizeFound = false;
        var weightFound = false;
        var lineHeightFound = false;

        if (Application.Current?.Resources.TryGetValue(styleKey, out var res) == true && res is Style style)
        {
            for (var current = style; current is not null; current = current.BasedOn)
            {
                foreach (var setterBase in current.Setters)
                {
                    if (setterBase is not Setter setter) continue;
                    if (!sizeFound && setter.Property == Microsoft.UI.Xaml.Controls.TextBlock.FontSizeProperty && setter.Value is double d)
                    {
                        size = d;
                        sizeFound = true;
                    }
                    else if (!weightFound && setter.Property == Microsoft.UI.Xaml.Controls.TextBlock.FontWeightProperty && setter.Value is FontWeight fw)
                    {
                        weight = fw;
                        weightFound = true;
                    }
                    else if (!lineHeightFound && setter.Property == Microsoft.UI.Xaml.Controls.TextBlock.LineHeightProperty && setter.Value is double lh)
                    {
                        lineHeight = lh;
                        lineHeightFound = true;
                    }
                }
            }
        }

        var metrics = (size, weight, lineHeight);
        s_typeRampCache[styleKey] = metrics;
        return metrics;
    }

    private static TextBlockElement StyledText(
        string text,
        string styleKey,
        double fallbackSize,
        FontWeight fallbackWeight,
        double fallbackLineHeight,
        ThemeRef foreground,
        AutomationHeadingLevel? heading = null,
        FontWeight? weightOverride = null)
    {
        var (size, weight, lineHeight) = GetPlatformTypeRamp(styleKey, fallbackSize, fallbackWeight, fallbackLineHeight);
        var el = TextBlock(text)
            .ApplyStyle(styleKey)
            .FontSize(size)
            .FontWeight(weightOverride ?? weight)
            .LineHeight(lineHeight)
            .Foreground(foreground);
        return heading is { } h ? el.HeadingLevel(h) : el;
    }

    public static TextBlockElement Subtitle(string text, AutomationHeadingLevel? heading = null) =>
        StyledText(text, "SubtitleTextBlockStyle", 20, FontWeights.SemiBold, 28, Theme.PrimaryText, heading);

    public static TextBlockElement BodyStrong(string text) =>
        StyledText(text, "BodyStrongTextBlockStyle", 14, FontWeights.SemiBold, 20, Theme.PrimaryText);

    public static TextBlockElement Body(string text) =>
        StyledText(text, "BodyTextBlockStyle", 14, FontWeights.Normal, 20, Theme.PrimaryText);

    public static TextBlockElement Caption(string text) =>
        StyledText(text, "CaptionTextBlockStyle", 12, FontWeights.Normal, 16, Theme.SecondaryText);

    public static TextBlockElement CaptionStrong(string text, AutomationHeadingLevel? heading = null) =>
        StyledText(text, "CaptionTextBlockStyle", 12, FontWeights.SemiBold, 16, Theme.SecondaryText, heading, FontWeights.SemiBold);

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

    /// <summary>
    /// Renders a decorative, theme-aware Segoe Fluent Icons glyph hidden from the UIA text tree
    /// via AccessibilityView.Raw so screen readers never announce private-use codepoints.
    /// </summary>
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

    /// <summary>
    /// Renders a crisp, theme-aware source icon — using a native 16x16 Git Pull Request vector
    /// PathIcon for GitHub and Segoe Fluent Icons for Email, Teams, Calendar, and SharePoint.
    /// </summary>
    public static Element SourceIcon(NotificationSource source, double size = 16)
    {
        if (source == NotificationSource.GitHub)
        {
            return Viewbox(
                Icon(PathIcon(GitHubPullRequestPath))
                    .Size(16, 16))
                .Size(size, size)
                .AccessibilityView(AccessibilityView.Raw)
                .Center();
        }

        return Glyph(GetGlyph(source), size, GetAccentForeground(source));
    }

    /// <summary>
    /// Renders the 32x32 timeline source node with consistent source iconography.
    /// </summary>
    public static Element EventSourceBadge(ActivityEvent activity) =>
        Border(SourceIcon(activity.Source, 16))
            .Size(32, 32)
            .CornerRadius(16)
            .Background(GetBadgeBackground(activity.Source))
            .WithBorder(ChipBorder, 1)
            .HAlign(HorizontalAlignment.Center)
            .ToolTip(GetDisplayName(activity.Source));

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
        NotificationSource.Email => GlyphMail,
        NotificationSource.Teams => GlyphChat,
        NotificationSource.Calendar => GlyphCalendar,
        NotificationSource.SharePoint => GlyphDocument,
        _ => GlyphInbox,
    };

    public static ThemeRef GetAccentForeground(NotificationSource source) => source switch
    {
        NotificationSource.Email => Theme.Ref(KeyEmailFg),
        NotificationSource.GitHub => Theme.Ref(KeyGitHubFg),
        NotificationSource.Teams => Theme.Ref(KeyTeamsFg),
        NotificationSource.Calendar => Theme.Ref(KeyCalendarFg),
        NotificationSource.SharePoint => Theme.Ref(KeySharePointFg),
        _ => Theme.SecondaryText,
    };

    public static ThemeRef GetBadgeBackground(NotificationSource source) => source switch
    {
        NotificationSource.Email => Theme.Ref(KeyEmailBg),
        NotificationSource.GitHub => Theme.Ref(KeyGitHubBg),
        NotificationSource.Teams => Theme.Ref(KeyTeamsBg),
        NotificationSource.Calendar => Theme.Ref(KeyCalendarBg),
        NotificationSource.SharePoint => Theme.Ref(KeySharePointBg),
        _ => Theme.SubtleFill,
    };

    public static string FormatRelativeShort(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var culture = CultureInfo.CurrentCulture;
        var delta = now - timestamp;
        if (delta.TotalMinutes < 1) return "Now";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes}m";
        if (delta.TotalHours < 24 && timestamp.LocalDateTime.Date == now.LocalDateTime.Date)
            return $"{(int)delta.TotalHours}h";
        if (timestamp.LocalDateTime.Date == now.LocalDateTime.Date.AddDays(-1))
            return "Yesterday";
        if (delta.TotalDays < 7)
            return timestamp.LocalDateTime.ToString("ddd", culture);
        return timestamp.LocalDateTime.ToString("m", culture);
    }

    public static string FormatRelativeAccessible(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var culture = CultureInfo.CurrentCulture;
        var delta = now - timestamp;
        if (delta.TotalMinutes < 1) return "Just now";
        if (delta.TotalMinutes < 60)
        {
            var mins = (int)delta.TotalMinutes;
            return mins == 1 ? "1 minute ago" : $"{mins} minutes ago";
        }
        if (delta.TotalHours < 24 && timestamp.LocalDateTime.Date == now.LocalDateTime.Date)
        {
            var hours = (int)delta.TotalHours;
            return hours == 1 ? "1 hour ago" : $"{hours} hours ago";
        }
        if (timestamp.LocalDateTime.Date == now.LocalDateTime.Date.AddDays(-1))
            return $"Yesterday at {timestamp.LocalDateTime.ToString("t", culture)}";
        if (delta.TotalDays < 7)
            return timestamp.LocalDateTime.ToString("dddd, MMMM d", culture);
        return timestamp.LocalDateTime.ToString("D", culture);
    }

    public static string FormatDayGroup(DateTimeOffset timestamp, DateTimeOffset now)
    {
        var culture = CultureInfo.CurrentCulture;
        var date = timestamp.LocalDateTime.Date;
        var today = now.LocalDateTime.Date;
        if (date == today) return "Today";
        if (date == today.AddDays(-1)) return "Yesterday";
        if ((today - date).TotalDays < 7)
            return $"{timestamp.LocalDateTime.ToString("dddd", culture)}, {timestamp.LocalDateTime.ToString("m", culture)}";
        return timestamp.LocalDateTime.ToString("D", culture);
    }

    public static string FormatTimeOfDay(DateTimeOffset timestamp) =>
        timestamp.LocalDateTime.ToString("t", CultureInfo.CurrentCulture);

    public static string FormatFullDateTime(DateTimeOffset timestamp) =>
        timestamp.LocalDateTime.ToString("f", CultureInfo.CurrentCulture);

    /// <summary>
    /// Creates a Span containing a Run bound via native XAML {ThemeResource TextFillColorSecondaryBrush}
    /// so inline secondary text updates automatically across Light, Dark, and High Contrast themes.
    /// </summary>
    public static Microsoft.UI.Xaml.Documents.Span CreateSecondaryRunSpan(string text)
    {
        const string xaml = """
            <Span xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Run Foreground="{ThemeResource TextFillColorSecondaryBrush}" />
            </Span>
            """;

        if (XamlReader.Load(xaml) is Microsoft.UI.Xaml.Documents.Span span &&
            span.Inlines.Count > 0 &&
            span.Inlines[0] is Microsoft.UI.Xaml.Documents.Run run)
        {
            run.Text = text;
            return span;
        }

        var fallback = new Microsoft.UI.Xaml.Documents.Span();
        fallback.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text });
        return fallback;
    }

    /// <summary>
    /// Displays the full text as a tooltip only when the TextBlock is actually ellipsized.
    /// </summary>
    public static void AttachTrimmedToolTip(TextBlock tb)
    {
        ToolTipService.SetToolTip(tb, tb.IsTextTrimmed ? tb.Text : null);
        if (tb.Tag is not string tag || tag != "trim-tt")
        {
            tb.Tag = "trim-tt";
            tb.IsTextTrimmedChanged += (sender, _) =>
            {
                ToolTipService.SetToolTip(sender, sender.IsTextTrimmed ? sender.Text : null);
            };
        }
    }

    /// <summary>
    /// Propagates a SelectorBar's AutomationName onto its internal ItemsView list and optionally
    /// assigns screen-reader-friendly accessible names (avoiding raw parentheses) to its items.
    /// </summary>
    public static void NameSelectorBarInnerList(
        SelectorBar bar,
        string listName,
        IReadOnlyList<string>? itemAccessibleNames = null)
    {
        static void ApplyNames(SelectorBar sb, string name, IReadOnlyList<string>? itemNames)
        {
            static void ApplyToInnerList(DependencyObject root, string listTitle)
            {
                var count = VisualTreeHelper.GetChildrenCount(root);
                for (var i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    if (child is ItemsView iv)
                    {
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(iv, listTitle);
                        return;
                    }
                    ApplyToInnerList(child, listTitle);
                }
            }

            ApplyToInnerList(sb, name);
            if (itemNames is not null)
            {
                var limit = Math.Min(sb.Items.Count, itemNames.Count);
                for (var i = 0; i < limit; i++)
                {
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(sb.Items[i], itemNames[i]);
                }
            }
        }

        ApplyNames(bar, listName, itemAccessibleNames);
        bar.Tag = (listName, itemAccessibleNames);
        if (bar.Resources.TryGetValue("sb-loaded-wired", out _) == false)
        {
            bar.Resources["sb-loaded-wired"] = true;
            bar.Loaded += (sender, _) =>
            {
                if (sender is SelectorBar sb &&
                    sb.Tag is ValueTuple<string, IReadOnlyList<string>?> info)
                {
                    ApplyNames(sb, info.Item1, info.Item2);
                }
            };
        }
    }
}
