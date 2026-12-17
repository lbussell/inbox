using System.Text;
using Inbox.Models;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shared;

internal static class Octicons
{
    private static readonly Dictionary<(string Name, Color Color, double Size), SvgImageSource> Sources = [];

    public static Element Subject(NotificationThread thread, double size = 16, bool onState = false)
    {
        var (icon, color) = (thread.Kind, thread.State) switch
        {
            (ThreadKind.PullRequest, SubjectState.Merged) => ("git-merge", InboxTheme.Merged),
            (ThreadKind.PullRequest, SubjectState.Closed) => ("git-pull-request-closed", InboxTheme.Closed),
            (ThreadKind.PullRequest, SubjectState.Draft) => ("git-pull-request-draft", InboxTheme.Muted),
            (ThreadKind.PullRequest, SubjectState.Open) => (thread.Details?.IsLocked == true
                ? "git-pull-request-locked" : "git-pull-request", InboxTheme.Open),
            (ThreadKind.PullRequest, _) => ("git-pull-request", InboxTheme.Muted),
            (_, SubjectState.NotPlanned or SubjectState.Duplicate) => ("skip", InboxTheme.Muted),
            (_, SubjectState.Completed) => ("issue-closed", InboxTheme.Merged),
            (_, SubjectState.Reopened) => ("issue-reopened", InboxTheme.Open),
            (_, SubjectState.Open) => (thread.Details?.IsLocked == true
                ? "issue-locked" : "issue-opened", InboxTheme.Open),
            _ => ("issue-opened", InboxTheme.Muted),
        };
        var locked = thread.Details?.IsLocked == true ? ", locked" : "";
        return Build(icon, onState ? InboxTheme.OnState : color, size).ToolTip($"{thread.KindLabel}, {thread.StateLabel}{locked}");
    }

    public static Element Event(ActivityEvent activity, NotificationThread thread, double size)
    {
        var (icon, color) = activity.Kind switch
        {
            ActivityKind.Review when activity.ReviewState == "APPROVED" => ("check-circle", InboxTheme.Open),
            ActivityKind.Review when activity.ReviewState == "CHANGES_REQUESTED" => ("x-circle", InboxTheme.Closed),
            ActivityKind.Opened => (thread.Kind == ThreadKind.Issue ? "issue-opened" : "git-pull-request", InboxTheme.Open),
            ActivityKind.Commit => ("git-commit", InboxTheme.Muted),
            ActivityKind.Merged => ("git-merge", InboxTheme.Merged),
            ActivityKind.Draft => ("git-pull-request-draft", InboxTheme.Muted),
            ActivityKind.Ready => ("git-pull-request", InboxTheme.Open),
            ActivityKind.Closed when thread.Kind == ThreadKind.PullRequest => ("git-pull-request-closed", InboxTheme.Closed),
            ActivityKind.Closed when thread.State is SubjectState.NotPlanned or SubjectState.Duplicate => ("skip", InboxTheme.Muted),
            ActivityKind.Closed => ("issue-closed", InboxTheme.Merged),
            ActivityKind.Reopened => (thread.Kind == ThreadKind.Issue ? "issue-reopened" : "git-pull-request", InboxTheme.Open),
            _ => ("comment", InboxTheme.Muted),
        };
        return Build(icon, color, size);
    }

    public static Element Check(bool failed) =>
        Build(failed ? "x-circle" : "check-circle", failed ? InboxTheme.Closed : InboxTheme.Open);

    // Use WinUI's SVG renderer directly. Converting SVG commands to PathIcon
    // geometry changes the origin of some relative moves after a closed path.
    private static Element Build(string name, ThemeRef color, double size = 16) =>
        Border(Empty()).Size(size, size)
            .Set(image =>
            {
                image.Tag = (name, color, size);
                SetSource(image, null);
            })
            .OnMount(image => image.ActualThemeChanged += SetSource)
            .OnUnmount(image => image.ActualThemeChanged -= SetSource)
            .AccessibilityHidden();

    private static void SetSource(FrameworkElement element, object? _)
    {
        if (element is not Microsoft.UI.Xaml.Controls.Border image || image.Tag is not (string name, ThemeRef tint, double size))
            return;

        var brush = ThemeRef.Resolve(tint.ResourceKey, image.ActualTheme == ElementTheme.Dark) as SolidColorBrush;
        var color = brush?.Color ?? new Windows.UI.ViewManagement.UISettings().GetColorValue(
            Windows.UI.ViewManagement.UIColorType.Foreground);
        if (!Sources.TryGetValue((name, color, size), out var source))
        {
            using var resource = typeof(Octicons).Assembly.GetManifestResourceStream($"Inbox.Assets.Octicons.{name}-16.svg")!;
            using var reader = new StreamReader(resource);
            var svg = reader.ReadToEnd().Replace("<svg ", $"<svg fill=\"#{color.R:X2}{color.G:X2}{color.B:X2}\" ");
            // Turn the original Octicon along the vertical timeline rail.
            if (name == "git-commit") svg = svg.Replace("<path ", "<path transform=\"rotate(90 8 8)\" ");
            // Render at twice the intended size so each pixel at 100% scale
            // blends four samples, including on the thin vertical commit rail.
            svg = svg.Replace("width=\"16\" height=\"16\"",
                FormattableString.Invariant($"width=\"{size}\" height=\"{size}\""));
            source = new SvgImageSource { RasterizePixelWidth = size * 2, RasterizePixelHeight = size * 2 };
            Sources[(name, color, size)] = source;
            LoadSvg(source, svg);
        }
        if (image.Background is not ImageBrush existing || existing.ImageSource != source)
            image.Background = new ImageBrush { ImageSource = source, Stretch = Stretch.Uniform };
    }

    private static async void LoadSvg(SvgImageSource source, string svg)
    {
        using var buffer = new MemoryStream(Encoding.UTF8.GetBytes(svg));
        using var stream = buffer.AsRandomAccessStream();
        await source.SetSourceAsync(stream);
    }
}
