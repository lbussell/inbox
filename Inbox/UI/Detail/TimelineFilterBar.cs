using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

/// <summary>
/// Responsive timeline filter (SelectorBar when all source tabs fit comfortably, falling back
/// to a DropDownButton on narrow widths or large text scales) paired with a sort selector.
/// Pure function driven by shell-provided available width so switching threads never flickers.
/// </summary>
internal static class TimelineFilterBar
{
    public static Element Build(
        NotificationSource[] orderedSources,
        IReadOnlyDictionary<NotificationSource, int> sourceCounts,
        int totalCount,
        NotificationSource? selectedSource,
        ActivitySortOrder sortOrder,
        double availableWidth,
        double textScaleFactor,
        Action<NotificationSource?> onSourceChanged,
        Action<ActivitySortOrder> onSortOrderChanged)
    {
        var sortLabel = sortOrder == ActivitySortOrder.Chronological ? "Oldest first" : "Newest first";
        var sortButton = DropDownButton(
                sortLabel,
                MenuItems(
                    RadioMenuItem(
                        "Oldest first",
                        "TimelineSortOrder",
                        sortOrder == ActivitySortOrder.Chronological,
                        () => onSortOrderChanged(ActivitySortOrder.Chronological)),
                    RadioMenuItem(
                        "Newest first",
                        "TimelineSortOrder",
                        sortOrder == ActivitySortOrder.NewestFirst,
                        () => onSortOrderChanged(ActivitySortOrder.NewestFirst))))
            .MinHeight(32)
            .HAlign(HorizontalAlignment.Right)
            .VAlign(VerticalAlignment.Center)
            .AutomationId("BtnTimelineSortOrder")
            .AutomationName($"{sortLabel}, timeline sort order");

        Element sourceFilterElement = Empty();
        if (orderedSources.Length > 1)
        {
            var estimatedTabsWidth = (80 + orderedSources.Length * 116) * textScaleFactor;
            var estimatedSortWidth = 148 * textScaleFactor;
            var useDropdown = availableWidth < estimatedTabsWidth + estimatedSortWidth;

            if (useDropdown)
            {
                var menuItems = new List<MenuFlyoutItemBase>
                {
                    RadioMenuItem(
                        $"All ({totalCount})",
                        "TimelineSourceFilter",
                        selectedSource is null,
                        () => onSourceChanged(null)),
                    MenuSeparator(),
                };

                foreach (var src in orderedSources)
                {
                    var captured = src;
                    var count = sourceCounts.GetValueOrDefault(captured);
                    menuItems.Add(
                        RadioMenuItem(
                            $"{InboxTheme.GetDisplayName(captured)} ({count})",
                            "TimelineSourceFilter",
                            selectedSource == captured,
                            () => onSourceChanged(captured)) with
                        {
                            IconElement = FontIcon(InboxTheme.GetGlyph(captured), fontSize: 16),
                        });
                }

                var label = selectedSource is { } active
                    ? $"Show: {InboxTheme.GetDisplayName(active)} ({sourceCounts.GetValueOrDefault(active)})"
                    : $"Show: All ({totalCount})";

                sourceFilterElement = DropDownButton(label, MenuItems(menuItems.ToArray()))
                    .MinHeight(32)
                    .HAlign(HorizontalAlignment.Left)
                    .VAlign(VerticalAlignment.Center)
                    .AutomationId("TimelineSourceFilterDropdown")
                    .AutomationName($"{label}, filter timeline by source");
            }
            else
            {
                var items = new List<SelectorBarItemData>
                {
                    SelectorBarItem($"All ({totalCount})"),
                };
                foreach (var src in orderedSources)
                {
                    items.Add(SelectorBarItem($"{InboxTheme.GetDisplayName(src)} ({sourceCounts.GetValueOrDefault(src)})"));
                }

                var selectedIdx = selectedSource is { } active
                    ? Array.IndexOf(orderedSources, active) + 1
                    : 0;
                if (selectedIdx < 0) selectedIdx = 0;

                sourceFilterElement = SelectorBar(
                        items: items.ToArray(),
                        selectedIndex: selectedIdx,
                        onSelectedIndexChanged: idx =>
                        {
                            if (idx <= 0)
                            {
                                onSourceChanged(null);
                            }
                            else if (idx - 1 < orderedSources.Length)
                            {
                                onSourceChanged(orderedSources[idx - 1]);
                            }
                        })
                    .HAlign(HorizontalAlignment.Left)
                    .Margin(-12, 0, 0, 0)
                    .AutomationId("TimelineSourceSelectorBar")
                    .AutomationName("Filter timeline by source");
            }
        }

        return Grid(
            columns: [GridSize.Star(1), GridSize.Auto],
            rows: [GridSize.Auto],
            sourceFilterElement.Grid(0, 0),
            sortButton.Grid(0, 1));
    }
}
