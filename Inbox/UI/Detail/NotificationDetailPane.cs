using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal sealed record NotificationDetailPaneProps(
    NotificationThread? Thread,
    NotificationSource? InitialSourceFilter,
    bool IsLoading,
    bool IsNarrowLayout,
    double AvailableWidth,
    double TextScaleFactor,
    bool HasAnyVisibleThreads,
    ActivitySortOrder SortOrder,
    DateTimeOffset Now,
    ElementRef<Control> DetailFocusRef,
    InboxActions Actions);

internal sealed class NotificationDetailPane : Component<NotificationDetailPaneProps>
{
    public override Element Render()
    {
        var p = Props;

        // Keyed by (threadId, initialSourceFilter) in App.cs so initial source filter naturally
        // initializes without a UseEffect mirroring props into state.
        var (selectedSource, setSelectedSource) = UseState(p.InitialSourceFilter);

        var thread = p.Thread;
        var (orderedSources, sourceCounts) = UseMemo(
            () =>
            {
                if (thread is null)
                {
                    return (
                        Array.Empty<NotificationSource>(),
                        (IReadOnlyDictionary<NotificationSource, int>)new Dictionary<NotificationSource, int>());
                }

                var counts = new Dictionary<NotificationSource, int>();
                foreach (var act in thread.Activities)
                {
                    counts[act.Source] = counts.GetValueOrDefault(act.Source) + 1;
                }
                return (InboxTheme.OrderSources(thread.Sources), (IReadOnlyDictionary<NotificationSource, int>)counts);
            },
            thread);

        var effectiveSource = selectedSource is { } chosen && orderedSources.Contains(chosen)
            ? chosen
            : (NotificationSource?)null;

        if (p.IsLoading)
        {
            return Border(
                VStack(12,
                    ProgressRing().Size(28, 28).HAlign(HorizontalAlignment.Center),
                    InboxTheme.SecondaryCaption("Loading activity\u2026").HAlign(HorizontalAlignment.Center)
                ).Center());
        }

        if (thread is null)
        {
            return BuildEmptySelection(p.HasAnyVisibleThreads);
        }

        IEnumerable<ActivityEvent> filtered = effectiveSource is { } filterSrc
            ? thread.Activities.Where(a => a.Source == filterSrc)
            : thread.Activities;

        var orderedActivities = (p.SortOrder == ActivitySortOrder.NewestFirst
            ? filtered.OrderByDescending(a => a.Timestamp)
            : filtered.OrderBy(a => a.Timestamp)).ToArray();

        var hPad = p.IsNarrowLayout ? 16.0 : 24.0;
        var headerRow = DetailHeader.Build(
            thread,
            p.IsNarrowLayout,
            p.DetailFocusRef,
            p.Actions.ToggleMute,
            p.Actions.ToggleArchive);

        var filterBar = TimelineFilterBar.Build(
            orderedSources: orderedSources,
            sourceCounts: sourceCounts,
            totalCount: thread.Activities.Length,
            selectedSource: effectiveSource,
            sortOrder: p.SortOrder,
            availableWidth: Math.Max(240, p.AvailableWidth - hPad * 2),
            textScaleFactor: p.TextScaleFactor,
            onSourceChanged: setSelectedSource,
            onSortOrderChanged: p.Actions.SetSortOrder);

        var stickyHeader = Border(
            VStack(12, headerRow, filterBar)
                .MaxWidth(ActivityTimeline.ColumnMaxWidth)
                .HAlign(HorizontalAlignment.Stretch))
            .Padding(hPad, 16, hPad, 12);

        var timelineEntries = ActivityTimeline.BuildEntries(orderedActivities, p.Now);
        var timelineBody = ActivityTimeline.Build(thread.Title, timelineEntries, hPad);

        return Grid(
            columns: [GridSize.Star(1)],
            rows: [GridSize.Auto, GridSize.Auto, GridSize.Star(1)],
            stickyHeader.Grid(0, 0),
            Border(Empty()).Height(1).Background(Theme.DividerStroke).Grid(1, 0),
            timelineBody.Grid(2, 0));
    }

    private static Element BuildEmptySelection(bool hasVisibleThreads)
    {
        if (!hasVisibleThreads)
        {
            return Border(
                VStack(8,
                    InboxTheme.Glyph(Glyphs.Inbox, 32, Theme.SecondaryText)
                        .HAlign(HorizontalAlignment.Center),
                    InboxTheme.SecondaryCaption("No notification selected")
                        .HAlign(HorizontalAlignment.Center)
                ).Center().Padding(32));
        }

        return Border(
            VStack(8,
                InboxTheme.Glyph(Glyphs.Inbox, 32, Theme.SecondaryText)
                    .HAlign(HorizontalAlignment.Center),
                TextBlock("Select a notification")
                    .SemiBold()
                    .HAlign(HorizontalAlignment.Center),
                InboxTheme.SecondaryCaption("Choose a conversation on the left to view its chronological activity timeline.")
                    .TextWrapping(TextWrapping.Wrap)
                    .TextAlignment(TextAlignment.Center)
                    .MaxWidth(320)
            ).Center().Padding(32));
    }
}
