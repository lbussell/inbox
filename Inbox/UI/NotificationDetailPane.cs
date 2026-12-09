using Inbox.Models;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI;

internal sealed record NotificationDetailPaneProps(
    NotificationThread? Thread,
    NotificationSource? InitialSourceFilter,
    bool IsLoading,
    bool IsNarrowLayout,
    double DetailPaneWidth,
    double TextScaleFactor,
    bool OpenedViaKeyboard,
    bool HasAnyVisibleThreads,
    ActivitySortOrder SortOrder,
    DateTimeOffset Now,
    Ref<Control?> DetailFocusRef,
    Action<ActivitySortOrder> OnSortOrderChanged,
    Action<string, bool> OnToggleMute,
    Action<string, bool> OnToggleArchive);

internal sealed class NotificationDetailPane : Component<NotificationDetailPaneProps>
{
    private sealed record TimelineEntry(
        string Key,
        string? DayLabel,
        bool IsFirstDay,
        ActivityEvent? Activity,
        int EventIndex,
        int TotalEvents,
        bool IsFirstInDay,
        bool IsLastInDay);

    public override Element Render()
    {
        var thread = Props.Thread;

        var orderedSources = thread is not null
            ? SourceVisuals.OrderSources(thread.Sources)
            : Array.Empty<NotificationSource>();

        var initialTabIdx = 0;
        if (Props.InitialSourceFilter is { } initSrc && orderedSources.Length > 1)
        {
            var foundIdx = Array.IndexOf(orderedSources, initSrc);
            if (foundIdx >= 0) initialTabIdx = foundIdx + 1;
        }

        var (sourceFilterIndex, setSourceFilterIndex) = UseState(initialTabIdx);
        var timelineListRef = UseRef<ItemsView?>(null);

        // Keep detail source tab synced when the user switches the list-pane source filter.
        UseEffect(() =>
        {
            setSourceFilterIndex(initialTabIdx);
        }, Props.InitialSourceFilter?.ToString() ?? "");

        var now = Props.Now;
        NotificationSource? activeSource = thread is not null &&
                                           orderedSources.Length > 1 &&
                                           sourceFilterIndex > 0 &&
                                           sourceFilterIndex <= orderedSources.Length
            ? orderedSources[sourceFilterIndex - 1]
            : null;

        var filteredActivities = thread is null
            ? new List<ActivityEvent>()
            : activeSource is { } sf
                ? thread.Activities.Where(a => a.Source == sf).ToList()
                : thread.Activities.ToList();

        var orderedActivities = Props.SortOrder == ActivitySortOrder.Chronological
            ? filteredActivities.OrderBy(a => a.Timestamp).ToList()
            : filteredActivities.OrderByDescending(a => a.Timestamp).ToList();

        var timelineEntries = BuildTimelineEntries(orderedActivities, now);

        // In narrow mode, focus the thread-named timeline list using Keyboard focus only when
        // opened via keyboard (avoiding an unsolicited heavy focus ring on pointer clicks).
        UseEffect(() =>
        {
            if (Props.IsNarrowLayout && thread is not null)
            {
                var focusState = Props.OpenedViaKeyboard ? FocusState.Keyboard : FocusState.Pointer;
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    ((Control?)timelineListRef.Current ?? Props.DetailFocusRef.Current)
                        ?.Focus(focusState);
                });
            }
        }, Props.IsNarrowLayout, thread?.Id ?? "", Props.OpenedViaKeyboard);

        if (Props.IsLoading)
        {
            // Keep loading calm: the list pane owns the single loading spinner.
            return Empty();
        }

        if (thread is null)
        {
            return BuildEmptySelection(Props.HasAnyVisibleThreads);
        }

        var hPad = Props.IsNarrowLayout ? 16 : 24;
        var detailWidth = Props.DetailPaneWidth;
        // Shared 840 DIP column across header, controls, and timeline cards:
        // fills 100% edge-to-edge at 1280px (852px inner) and centers cleanly on 1920px ultrawide
        // while keeping body lines within a comfortable editorial reading measure with no empty card gap.
        const double columnMaxWidth = 840.0;

        var stickyHeader = BuildDetailHeader(
            thread,
            orderedSources,
            sourceFilterIndex,
            setSourceFilterIndex,
            Props.SortOrder,
            Props.OnSortOrderChanged,
            Props.IsNarrowLayout,
            detailWidth,
            Props.TextScaleFactor,
            columnMaxWidth,
            hPad,
            Props.DetailFocusRef);

        var timelineBody = BuildChronologicalTimeline(
            thread.Title,
            Props.SortOrder,
            timelineEntries,
            hPad,
            24,
            columnMaxWidth,
            timelineListRef);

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
                    SourceVisuals.Glyph(SourceVisuals.GlyphInbox, 32, Theme.SecondaryText)
                        .HAlign(HorizontalAlignment.Center),
                    SourceVisuals.Caption("No notification selected")
                        .Foreground(Theme.SecondaryText)
                        .HAlign(HorizontalAlignment.Center)
                ).Center().Padding(32));
        }

        return Border(
            VStack(10,
                SourceVisuals.Glyph(SourceVisuals.GlyphInbox, 32, Theme.SecondaryText)
                    .HAlign(HorizontalAlignment.Center),
                SourceVisuals.Subtitle("Select a notification")
                    .HAlign(HorizontalAlignment.Center),
                SourceVisuals.Body("Choose a unified thread on the left to inspect its chronological activity across GitHub, Teams, Email, Calendar, and SharePoint.")
                    .Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.Wrap)
                    .TextAlignment(TextAlignment.Center)
                    .MaxWidth(360)
                    .HAlign(HorizontalAlignment.Center)
            ).Center().Padding(32));
    }

    private Element BuildDetailHeader(
        NotificationThread thread,
        NotificationSource[] orderedSources,
        int sourceFilterIndex,
        Action<int> setSourceFilterIndex,
        ActivitySortOrder sortOrder,
        Action<ActivitySortOrder> setSortOrder,
        bool isNarrow,
        double detailWidth,
        double textScaleFactor,
        double columnMaxWidth,
        double hPad,
        Ref<Control?> detailFocusRef)
    {
        // Keep two-pane titles single-line (with trim tooltip) so the cross-pane divider aligns
        // to 0 DIP across all wide widths (860px+); wrap up to 2 lines in narrow single-pane mode.
        var baseTitle = SourceVisuals.Subtitle(thread.Title, AutomationHeadingLevel.Level1)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .IsTextSelectionEnabled(true)
            .VAlign(VerticalAlignment.Center)
            .Set(SourceVisuals.AttachTrimmedToolTip)
            .AutomationId("DetailThreadTitle");

        var titleBlock = isNarrow
            ? baseTitle.TextWrapping(TextWrapping.WrapWholeWords).MaxLines(2)
            : baseTitle.MaxLines(1);

        Element titleCluster = thread.IsMuted
            ? Grid(
                columns: [GridSize.Star(1), GridSize.Auto],
                rows: [GridSize.Auto],
                titleBlock.Grid(0, 0),
                SourceVisuals.Glyph(SourceVisuals.GlyphMute, 14, Theme.SecondaryText)
                    .Margin(8, 0, 0, 0)
                    .VAlign(VerticalAlignment.Center)
                    .ToolTip("Notifications muted")
                    .Grid(0, 1))
                .Margin(0, 8, 12, 8)
            : titleBlock.Margin(0, 8, 12, 8);

        var muteLabel = thread.IsMuted ? "Unmute notifications" : "Mute notifications";
        var archiveLabel = thread.IsArchived ? "Restore" : "Archive";
        var archiveTooltip = thread.IsArchived
            ? "Restore to Inbox"
            : "Archive (Delete)";

        // Collapse Archive to icon-only when the detail pane is compact (scaled for Windows text size).
        var collapseArchiveLabel = detailWidth < 640.0 * textScaleFactor;
        Element archiveContent = collapseArchiveLabel
            ? Icon(FontIcon(thread.IsArchived ? SourceVisuals.GlyphRestore : SourceVisuals.GlyphArchive, fontSize: 16))
            : HStack(8,
                Icon(FontIcon(thread.IsArchived ? SourceVisuals.GlyphRestore : SourceVisuals.GlyphArchive, fontSize: 16)),
                TextBlock(archiveLabel).VAlign(VerticalAlignment.Center));

        var archiveButton = Button(
                archiveContent,
                () => Props.OnToggleArchive(thread.Id, !thread.IsArchived))
            .SubtleButton()
            .MinWidth(collapseArchiveLabel ? 40 : 0)
            .MinHeight(32)
            .Padding(collapseArchiveLabel ? 8 : 10, 5)
            .VAlign(VerticalAlignment.Center)
            .AccessKey("A")
            .Set(btn =>
            {
                detailFocusRef.Current = btn;
                AutomationProperties.SetAcceleratorKey(btn, thread.IsArchived ? "" : "Delete");
            })
            .AutomationId("BtnDetailArchive")
            .AutomationName(archiveLabel)
            .ToolTip(archiveTooltip);

        var moreItems = new List<Microsoft.UI.Reactor.Core.MenuFlyoutItemBase>();
        foreach (var src in orderedSources)
        {
            var sourceName = SourceVisuals.GetDisplayName(src);
            moreItems.Add(MenuItem($"Open in {sourceName}", () => { }) with
            {
                IconElement = FontIcon(SourceVisuals.GlyphOpen, fontSize: 16),
            });
        }
        if (moreItems.Count > 0)
        {
            moreItems.Add(MenuSeparator());
        }
        moreItems.Add(MenuItem(muteLabel, () => Props.OnToggleMute(thread.Id, !thread.IsMuted)) with
        {
            IconElement = FontIcon(thread.IsMuted ? SourceVisuals.GlyphUnmute : SourceVisuals.GlyphMute, fontSize: 16),
        });
        moreItems.Add(MenuItem("Copy title", () =>
        {
            var pkg = new DataPackage();
            pkg.SetText(thread.Title);
            Clipboard.SetContent(pkg);
        }) with
        {
            IconElement = FontIcon(SourceVisuals.GlyphCopy, fontSize: 16),
        });

        var moreButton = Button(
                Icon(FontIcon(SourceVisuals.GlyphMore, fontSize: 16)),
                onClick: null)
            .SubtleButton()
            .MinWidth(40)
            .MinHeight(32)
            .Padding(8, 5)
            .VAlign(VerticalAlignment.Center)
            .AccessKey("M")
            .WithFlyout(MenuItems(moreItems.ToArray()))
            .AutomationId("BtnDetailMoreActions")
            .AutomationName("More actions")
            .ToolTip("More actions");

        var actionsCluster = HStack(4, archiveButton, moreButton)
            .VAlign(VerticalAlignment.Center);

        var headerRow0Content = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            titleCluster.Grid(0, 0),
            actionsCluster.Grid(0, 1))
            .MaxWidth(columnMaxWidth)
            .HAlign(HorizontalAlignment.Stretch);

        // Row 0 (MinHeight 52 DIP): shares the 840 DIP max column with controls & timeline cards.
        var headerTopSection = Border(headerRow0Content)
            .MinHeight(52)
            .Padding(hPad, 0, hPad, 0);

        // Row 1 (MinHeight 48 DIP): switch between SelectorBar tabs and the compact Show: dropdown
        // based on source count, live pane width, and Windows TextScaleFactor.
        Element sourceFilterControl;
        var minTabPaneWidth = (orderedSources.Length switch
        {
            <= 3 => 520.0,
            4 => 640.0,
            _ => 780.0,
        }) * textScaleFactor;
        var useSelectorBar = detailWidth >= minTabPaneWidth;
        if (orderedSources.Length <= 1)
        {
            var singleLabel = orderedSources.Length == 1
                ? $"{SourceVisuals.GetDisplayName(orderedSources[0])} \u00B7 {thread.Activities.Length} {(thread.Activities.Length == 1 ? "event" : "events")}"
                : $"{thread.Activities.Length} {(thread.Activities.Length == 1 ? "event" : "events")}";

            sourceFilterControl = SourceVisuals.Caption(singleLabel)
                .VAlign(VerticalAlignment.Center);
        }
        else
        {
            var sourceCounts = thread.Activities
                .GroupBy(a => a.Source)
                .ToDictionary(g => g.Key, g => g.Count());

            var safeFilterIdx = Math.Clamp(sourceFilterIndex, 0, orderedSources.Length);

            if (useSelectorBar)
            {
                var totalCount = thread.Activities.Length;
                var selectorItems = new List<SelectorBarItemData>
                {
                    SelectorBarItem($"All ({totalCount})"),
                };
                var accessibleItemNames = new List<string>
                {
                    $"All, {totalCount} {(totalCount == 1 ? "activity" : "activities")}",
                };

                foreach (var src in orderedSources)
                {
                    var count = sourceCounts.GetValueOrDefault(src, 0);
                    var displayName = SourceVisuals.GetDisplayName(src);
                    selectorItems.Add(SelectorBarItem($"{displayName} ({count})"));
                    accessibleItemNames.Add($"{displayName}, {count} {(count == 1 ? "activity" : "activities")}");
                }

                sourceFilterControl = SelectorBar(
                    selectorItems.ToArray(),
                    selectedIndex: safeFilterIdx,
                    onSelectedIndexChanged: setSourceFilterIndex)
                    .Margin(-12, 0, 8, 0)
                    .VAlign(VerticalAlignment.Center)
                    .Set(sb => SourceVisuals.NameSelectorBarInnerList(sb, "Filter timeline by source", accessibleItemNames))
                    .AutomationId("DetailSourceSelectorBar");
            }
            else
            {
                var currentLabel = safeFilterIdx == 0
                    ? $"Show: All ({thread.Activities.Length})"
                    : $"Show: {SourceVisuals.GetDisplayName(orderedSources[safeFilterIdx - 1])} ({sourceCounts.GetValueOrDefault(orderedSources[safeFilterIdx - 1], 0)})";

                var filterMenuItems = new List<Microsoft.UI.Reactor.Core.MenuFlyoutItemBase>
                {
                    RadioMenuItem(
                        $"All ({thread.Activities.Length})",
                        "DetailSourceFilter",
                        safeFilterIdx == 0,
                        () => setSourceFilterIndex(0)),
                    MenuSeparator(),
                };

                for (var i = 0; i < orderedSources.Length; i++)
                {
                    var capturedIdx = i + 1;
                    var src = orderedSources[i];
                    var count = sourceCounts.GetValueOrDefault(src, 0);
                    filterMenuItems.Add(RadioMenuItem(
                        $"{SourceVisuals.GetDisplayName(src)} ({count})",
                        "DetailSourceFilter",
                        safeFilterIdx == capturedIdx,
                        () => setSourceFilterIndex(capturedIdx)));
                }

                sourceFilterControl = DropDownButton(currentLabel, MenuItems(filterMenuItems.ToArray()))
                    .Margin(0, 0, 8, 0)
                    .VAlign(VerticalAlignment.Center)
                    .HAlign(HorizontalAlignment.Left)
                    .AutomationId("BtnDetailSourceFilter")
                    .AutomationName($"{currentLabel}, filter timeline by source");
            }
        }

        var sortLabel = sortOrder == ActivitySortOrder.Chronological ? "Oldest first" : "Newest first";
        var sortDropDown = DropDownButton(
            sortLabel,
            MenuItems(
                RadioMenuItem(
                    "Oldest first",
                    "TimelineSort",
                    sortOrder == ActivitySortOrder.Chronological,
                    () => setSortOrder(ActivitySortOrder.Chronological)),
                RadioMenuItem(
                    "Newest first",
                    "TimelineSort",
                    sortOrder == ActivitySortOrder.NewestFirst,
                    () => setSortOrder(ActivitySortOrder.NewestFirst))))
            .VAlign(VerticalAlignment.Center)
            .AccessKey("O")
            .AutomationId("BtnTimelineSortOrder")
            .AutomationName($"{sortLabel}, timeline sort order")
            .ToolTip("Change timeline sort order");

        var controlsRowContent = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Star(1)],
            sourceFilterControl.Grid(0, 0),
            sortDropDown.Grid(0, 1))
            .MaxWidth(columnMaxWidth)
            .HAlign(HorizontalAlignment.Stretch);

        var controlsSection = Border(controlsRowContent)
            .MinHeight(48)
            .Padding(hPad, 0, hPad, 0);

        return VStack(0, headerTopSection, controlsSection);
    }

    private static List<TimelineEntry> BuildTimelineEntries(
        IReadOnlyList<ActivityEvent> orderedActivities,
        DateTimeOffset now)
    {
        var entries = new List<TimelineEntry>();
        string? currentDayLabel = null;
        var totalEvents = orderedActivities.Count;

        for (var i = 0; i < totalEvents; i++)
        {
            var activity = orderedActivities[i];
            var dayLabel = SourceVisuals.FormatDayGroup(activity.Timestamp, now);
            var isFirstInDay = dayLabel != currentDayLabel;
            var isLastInDay = i == totalEvents - 1 ||
                              SourceVisuals.FormatDayGroup(orderedActivities[i + 1].Timestamp, now) != dayLabel;

            if (isFirstInDay)
            {
                currentDayLabel = dayLabel;
                entries.Add(new TimelineEntry($"day-{dayLabel}", dayLabel, entries.Count == 0, null, 0, totalEvents, false, false));
            }

            entries.Add(new TimelineEntry(activity.Id, null, false, activity, i + 1, totalEvents, isFirstInDay, isLastInDay));
        }

        return entries;
    }

    private Element BuildChronologicalTimeline(
        string threadTitle,
        ActivitySortOrder sortOrder,
        IReadOnlyList<TimelineEntry> entries,
        double hPad,
        double bottomPad,
        double columnMaxWidth,
        Ref<ItemsView?> timelineListRef)
    {
        if (entries.Count == 0)
        {
            return Empty();
        }

        var timelineName = sortOrder == ActivitySortOrder.Chronological
            ? $"{threadTitle}, chronological activity timeline"
            : $"{threadTitle}, newest-first activity timeline";

        // WinUI 3 ItemsView (SelectionMode=None, IsItemInvokedEnabled=false) keeps body text cleanly
        // selectable with pointer gestures while Enter and right-click / Shift+F10 open the source.
        return ItemsView(
            entries,
            entry => entry.Key,
            (entry, _) => entry.DayLabel is not null
                ? BuildDayDivider(entry.DayLabel, entry.IsFirstDay, columnMaxWidth)
                : BuildTimelineEventRow(entry.Activity!, entry.EventIndex, entry.TotalEvents, entry.IsFirstInDay, entry.IsLastInDay, columnMaxWidth))
            .Padding(hPad, 12, hPad, bottomPad)
            .Set(iv =>
            {
                timelineListRef.Current = iv;
                iv.SelectionMode = ItemsViewSelectionMode.None;
                iv.IsItemInvokedEnabled = false;
                iv.FocusVisualMargin = new Thickness(4);
                if (!iv.Resources.ContainsKey("ItemContainerPointerOverBackground"))
                {
                    var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    iv.Resources["ItemContainerPointerOverBackground"] = transparent;
                    iv.Resources["ItemContainerPressedBackground"] = transparent;
                }
            })
            .AutomationId("TimelineScrollView")
            .AutomationName(timelineName);
    }

    private static Element BuildDayDivider(string dayLabel, bool isFirstGroup, double columnMaxWidth)
    {
        return ItemContainer(
            SourceVisuals.BodyStrong(dayLabel)
                .HeadingLevel(AutomationHeadingLevel.Level2)
                .Foreground(Theme.SecondaryText)
                .Margin(0, isFirstGroup ? 0 : 12, 0, 8))
            .MaxWidth(columnMaxWidth)
            .HAlign(HorizontalAlignment.Stretch)
            .IsTabStop(false)
            .AccessibilityView(AccessibilityView.Raw);
    }

    private Element BuildTimelineEventRow(
        ActivityEvent activity,
        int positionInSet,
        int sizeOfSet,
        bool isFirstInDay,
        bool isLastInDay,
        double columnMaxWidth)
    {
        // Continuous 3-row rail aligned on a clean 4px rhythm:
        // Row 0 (6 DIP): upper connector meeting previous row cleanly.
        // Row 1 (32 DIP): source circle with crisp 16px Fluent icon (center 6 + 16 = 22 DIP = card header 12 + 10).
        // Row 2 (Star): lower connector extending through card spacing to next row.
        var topConnector = isFirstInDay
            ? Empty()
            : Border(Empty())
                .Width(2)
                .Background(Theme.CardStroke)
                .HAlign(HorizontalAlignment.Center);

        var sourceNode = SourceVisuals.EventSourceBadge(activity);

        var bottomConnector = isLastInDay
            ? Empty()
            : Border(Empty())
                .Width(2)
                .Background(Theme.CardStroke)
                .HAlign(HorizontalAlignment.Center);

        var rail = Grid(
            columns: [GridSize.Px(32)],
            rows: [GridSize.Px(6), GridSize.Auto, GridSize.Star(1)],
            topConnector.Grid(0, 0),
            sourceNode.Grid(1, 0),
            bottomConnector.Grid(2, 0))
            .Margin(0, 0, 12, 0);

        // Single TextBlock with SemiBold PrimaryText actor Run + native XAML {ThemeResource TextFillColorSecondaryBrush}
        // headline Span so wrapped headlines flow naturally and update automatically across Light, Dark, and High Contrast.
        var actorName = activity.Actor.DisplayName;
        var headline = activity.Headline;
        var actorHeadlineBlock = SourceVisuals.Body("")
            .TextWrapping(TextWrapping.WrapWholeWords)
            .VAlign(VerticalAlignment.Top)
            .Margin(0, 0, 12, 0)
            .Set(tb =>
            {
                var sig = $"{actorName}\0{headline}";
                if (tb.Tag is string existing && existing == sig)
                {
                    return;
                }

                tb.Tag = sig;
                tb.Inlines.Clear();
                tb.Inlines.Add(new Run
                {
                    Text = actorName,
                    FontWeight = FontWeights.SemiBold,
                });
                tb.Inlines.Add(SourceVisuals.CreateSecondaryRunSpan($" {headline}"));
            });

        var formattedTime = SourceVisuals.FormatTimeOfDay(activity.Timestamp);
        var fullDateTime = SourceVisuals.FormatFullDateTime(activity.Timestamp);
        var sourceName = SourceVisuals.GetDisplayName(activity.Source);

        var timeBlock = SourceVisuals.Caption(formattedTime)
            .VAlign(VerticalAlignment.Top)
            .Margin(0, 2, 0, 0)
            .ToolTip(fullDateTime);

        var cardHeader = Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            actorHeadlineBlock.Grid(0, 0),
            timeBlock.Grid(0, 1));

        var bodyText = SourceVisuals.Body(activity.Body)
            .TextWrapping(TextWrapping.Wrap)
            .IsTextSelectionEnabled(true);

        var card = Border(
            VStack(4,
                cardHeader,
                bodyText))
            .Background(Theme.CardBackground)
            .WithBorder(Theme.CardStroke, 1)
            .CornerRadius(SourceVisuals.ControlCornerRadius)
            .Padding(16, 12)
            .Margin(0, 0, 0, isLastInDay ? 4 : 8);

        var accessibleEventName =
            $"{activity.Actor.DisplayName} {activity.Headline}, {sourceName}, {fullDateTime}";

        var eventContextMenu = MenuItems(
            MenuItem($"Open in {sourceName}", () => { }) with
            {
                IconElement = FontIcon(SourceVisuals.GlyphOpen, fontSize: 16),
            },
            MenuItem("Copy message", () =>
            {
                var pkg = new DataPackage();
                pkg.SetText($"{activity.Actor.DisplayName} {activity.Headline}\n{activity.Body}");
                Clipboard.SetContent(pkg);
            }) with
            {
                IconElement = FontIcon(SourceVisuals.GlyphCopy, fontSize: 16),
            });

        var rowGrid = Grid(
            columns: [GridSize.Auto, GridSize.Star(1)],
            rows: [GridSize.Auto],
            rail.Grid(0, 0),
            card.Grid(0, 1));

        // Shared 840 DIP max width on ItemContainer keeps focus rects 1:1 with the card and aligned
        // with the header & controls at every window width.
        return ItemContainer(rowGrid)
            .MaxWidth(columnMaxWidth)
            .HAlign(HorizontalAlignment.Stretch)
            .IsTabStop(true)
            .WithContextFlyout(eventContextMenu)
            .Set(ic =>
            {
                AutomationProperties.SetPositionInSet(ic, positionInSet);
                AutomationProperties.SetSizeOfSet(ic, sizeOfSet);
                AutomationProperties.SetFullDescription(ic, activity.Body);
            })
            .AutomationId($"ActivityItem_{activity.Id}")
            .AutomationName(accessibleEventName);
    }
}
