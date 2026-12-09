using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

/// <summary>
/// Pure visual row for a single notification thread inside the inbox list.
/// </summary>
internal static class ThreadRow
{
    public static Element Build(
        NotificationThread thread,
        DateTimeOffset now,
        bool isCompact,
        bool isNarrow,
        string trimmedQuery)
    {
        var timestampLabel = RelativeTime.FormatShort(thread.LastActivityAt, now);
        var fullDateTime = RelativeTime.FormatFullDateTime(thread.LastActivityAt);

        var titleText = Body(thread.Title)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(1)
            .WithTrimmedToolTip();

        Element metaCluster = thread.IsMuted
            ? HStack(4,
                InboxTheme.Glyph(Glyphs.Mute, 12, Theme.SecondaryText)
                    .ToolTip("Muted"),
                InboxTheme.SecondaryCaption(timestampLabel)
                    .VAlign(VerticalAlignment.Center)
                    .ToolTip(fullDateTime))
            : InboxTheme.SecondaryCaption(timestampLabel)
                .VAlign(VerticalAlignment.Center)
                .ToolTip(fullDateTime);

        var topLine = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            titleText.Grid(0, 0),
            metaCluster
                .Margin(10, 0, 0, 0)
                .VAlign(VerticalAlignment.Center)
                .Grid(0, 1));

        var previewText = InboxTheme.SecondaryCaption(ThreadSearch.GetPreviewText(thread, trimmedQuery))
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(1);

        var vPad = isCompact ? 6.0 : 10.0;
        // 8 DIP extra left inset inside ListViewItem's default 12 DIP padding gives a 20 DIP total
        // inset (~13 DIP clear gap beside the blue selection indicator bar).
        var leftPad = isNarrow ? 4.0 : 8.0;

        return Border(VStack(isCompact ? 2 : 3, topLine, previewText))
            .Padding(leftPad, vPad, 4, vPad)
            .HAlign(HorizontalAlignment.Stretch);
    }

    public static string AccessibleName(NotificationThread thread, DateTimeOffset now)
    {
        var mutedPart = thread.IsMuted ? ", muted" : "";
        var relTime = RelativeTime.FormatAccessible(thread.LastActivityAt, now);
        return $"{thread.Title}{mutedPart}, {relTime}. {thread.SummaryPreview}";
    }
}
