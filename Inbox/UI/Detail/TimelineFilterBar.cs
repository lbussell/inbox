using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal sealed record TimelineFilterBarProps(
    NotificationSource[] OrderedSources,
    IReadOnlyDictionary<NotificationSource, int> SourceCounts,
    int TotalCount,
    NotificationSource? SelectedSource,
    ActivitySortOrder SortOrder,
    double TextScaleFactor,
    Action<NotificationSource?> OnSourceChanged,
    Action<ActivitySortOrder> OnSortOrderChanged);

/// <summary>
/// Responsive timeline filter (SelectorBar when all source tabs fit comfortably, falling back
/// to a DropDownButton on narrow widths or large text scales) paired with a sort selector.
/// </summary>
internal sealed class TimelineFilterBar : Component<TimelineFilterBarProps>
{
    public override Element Render()
    {
        var p = Props;
        var (barWidth, setBarWidth) = UseState(760.0);

        var sortLabel = p.SortOrder == ActivitySortOrder.Chronological ? "Oldest first" : "Newest first";
        var sortButton = DropDownButton(
                sortLabel,
                MenuItems(
                    RadioMenuItem(
                        "Oldest first",
                        "TimelineSortOrder",
                        p.SortOrder == ActivitySortOrder.Chronological,
                        () => p.OnSortOrderChanged(ActivitySortOrder.Chronological)),
                    RadioMenuItem(
                        "Newest first",
                        "TimelineSortOrder",
                        p.SortOrder == ActivitySortOrder.NewestFirst,
                        () => p.OnSortOrderChanged(ActivitySortOrder.NewestFirst))))
            .MinHeight(32)
            .HAlign(HorizontalAlignment.Right)
            .VAlign(VerticalAlignment.Center)
            .AutomationId("BtnTimelineSortOrder")
            .AutomationName($"{sortLabel}, timeline sort order");

        Element sourceFilterElement = Empty();
        if (p.OrderedSources.Length > 1)
        {
            var estimatedTabsWidth = (80 + p.OrderedSources.Length * 116) * p.TextScaleFactor;
            var estimatedSortWidth = 148 * p.TextScaleFactor;
            var useDropdown = barWidth < estimatedTabsWidth + estimatedSortWidth;

            if (useDropdown)
            {
                var menuItems = new List<MenuFlyoutItemBase>
                {
                    RadioMenuItem(
                        $"All ({p.TotalCount})",
                        "TimelineSourceFilter",
                        p.SelectedSource is null,
                        () => p.OnSourceChanged(null)),
                    MenuSeparator(),
                };

                foreach (var src in p.OrderedSources)
                {
                    var captured = src;
                    var count = p.SourceCounts.GetValueOrDefault(captured);
                    menuItems.Add(
                        RadioMenuItem(
                            $"{InboxTheme.GetDisplayName(captured)} ({count})",
                            "TimelineSourceFilter",
                            p.SelectedSource == captured,
                            () => p.OnSourceChanged(captured)) with
                        {
                            IconElement = FontIcon(InboxTheme.GetGlyph(captured), fontSize: 16),
                        });
                }

                var label = p.SelectedSource is { } active
                    ? $"Show: {InboxTheme.GetDisplayName(active)} ({p.SourceCounts.GetValueOrDefault(active)})"
                    : $"Show: All ({p.TotalCount})";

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
                    SelectorBarItem($"All ({p.TotalCount})"),
                };
                foreach (var src in p.OrderedSources)
                {
                    items.Add(SelectorBarItem($"{InboxTheme.GetDisplayName(src)} ({p.SourceCounts.GetValueOrDefault(src)})"));
                }

                var selectedIdx = p.SelectedSource is { } active
                    ? Array.IndexOf(p.OrderedSources, active) + 1
                    : 0;
                if (selectedIdx < 0) selectedIdx = 0;

                sourceFilterElement = SelectorBar(
                        items: items.ToArray(),
                        selectedIndex: selectedIdx,
                        onSelectedIndexChanged: idx =>
                        {
                            if (idx <= 0)
                            {
                                p.OnSourceChanged(null);
                            }
                            else if (idx - 1 < p.OrderedSources.Length)
                            {
                                p.OnSourceChanged(p.OrderedSources[idx - 1]);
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
            sortButton.Grid(0, 1))
            .OnSizeChanged((_, args) =>
            {
                var w = Math.Round(args.NewSize.Width);
                if (w > 0 && Math.Abs(w - barWidth) >= 12)
                {
                    setBarWidth(w);
                }
            });
    }
}
