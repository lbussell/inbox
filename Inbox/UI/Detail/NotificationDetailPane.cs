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
        var orderedSources = thread is not null
            ? InboxTheme.OrderSources(thread.Sources)
            : Array.Empty<NotificationSource>();

        var effectiveSource = selectedSource is { } chosen && orderedSources.Contains(chosen)
            ? chosen
            : (NotificationSource?)null;

        // In narrow single-pane drill-in, move focus onto the detail command bar cleanly.
        UseEffect(() =>
        {
            if (p.IsNarrowLayout && thread is not null)
            {
                p.DetailFocusRef.Current?.Focus(FocusState.Programmatic);
            }
        }, p.IsNarrowLayout, thread?.Id ?? "");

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

        var sourceCounts = new Dictionary<NotificationSource, int>();
        foreach (var act in thread.Activities)
        {
            sourceCounts[act.Source] = sourceCounts.GetValueOrDefault(act.Source) + 1;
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

        var filterBar = Component<TimelineFilterBar, TimelineFilterBarProps>(
            new TimelineFilterBarProps(
                OrderedSources: orderedSources,
                SourceCounts: sourceCounts,
                TotalCount: thread.Activities.Length,
                SelectedSource: effectiveSource,
                SortOrder: p.SortOrder,
                TextScaleFactor: p.TextScaleFactor,
                OnSourceChanged: setSelectedSource,
                OnSortOrderChanged: p.Actions.SetSortOrder));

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
