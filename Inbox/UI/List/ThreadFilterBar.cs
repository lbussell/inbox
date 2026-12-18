using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal static class ThreadFilterBar
{
    private static readonly string[] StatusNames = ["Any state", "Open", "Draft", "Closed", "Merged", "Checks failed"];
    private static readonly string[] ReasonNames = ["Any reason", "Assigned to you", "You opened", "Mentioned",
        "Review requested", "Participating"];

    public static Element Build(string[] repositories, ThreadFilters filters, double scale, Action<ThreadFilters> change,
        NotificationRange range, MenuFlyoutItemBase dates, Action clear, Action<bool> repositoryPickerOpen)
    {
        var selected = Array.FindIndex(repositories,
            name => name.Equals(filters.Repository, StringComparison.OrdinalIgnoreCase));
        var repository = ComboBox(repositories, Math.Max(0, selected), i =>
            {
                if (i < 0 || i >= repositories.Length) return;
                var value = i == 0 ? null : repositories[i];
                if (value != filters.Repository) change(filters with { Repository = value });
            })
            .DropDownOpened(() => repositoryPickerOpen(true))
            .DropDownClosed(() => repositoryPickerOpen(false))
            .HAlign(HorizontalAlignment.Stretch)
            .AutomationId("RepositoryFilter")
            .AutomationName("Filter by repository")
            .ToolTip(filters.Repository ?? "All repositories");

        var statusItems = Enum.GetValues<StatusFilter>().Select(status =>
            RadioMenuItem(StatusNames[(int)status], "Status", filters.Status == status,
                () => change(filters with { Status = status }))).ToArray();
        var reasonItems = Enum.GetValues<ReasonFilter>().Select(reason =>
            RadioMenuItem(ReasonNames[(int)reason], "Reason", filters.Reason == reason,
                () => change(filters with { Reason = reason }))).ToArray();

        var menu = MenuItems(
            RadioMenuItem("All types", "Kind", filters.Kind == null, () => change(filters with { Kind = null })),
            RadioMenuItem("Issues", "Kind", filters.Kind == ThreadKind.Issue, () => change(filters with { Kind = ThreadKind.Issue })),
            RadioMenuItem("Pull requests", "Kind", filters.Kind == ThreadKind.PullRequest, () => change(filters with { Kind = ThreadKind.PullRequest })),
            MenuSeparator(),
            MenuSubItem("State", statusItems),
            MenuSubItem("Reason", reasonItems),
            dates,
            MenuSeparator(),
            MenuItem("Clear filters", clear));

        var labels = new List<string>();
        if (filters.Kind != null) labels.Add(filters.Kind == ThreadKind.Issue ? "Issues" : "Pull requests");
        if (filters.Status != StatusFilter.Any) labels.Add(StatusNames[(int)filters.Status]);
        if (filters.Reason != ReasonFilter.Any) labels.Add(ReasonNames[(int)filters.Reason]);
        var summary = string.Join(", ", labels);
        var active = labels.Count + (range == default ? 0 : 1);

        var filter = Button(HStack(6,
                Icon(FontIcon(Glyphs.Filter, fontSize: 14)),
                scale <= 1.3 ? TextBlock(active == 0 ? "Filters" : $"Filters ({active})") : Empty()),
                onClick: null)
            .WithFlyout(menu)
            .Margin(8, 0, 0, 0)
            .MinWidth(36)
            .MinHeight(32)
            .AutomationName($"Filter by type, state, reason, or date updated. {range.Label}")
            .ToolTip($"Filter by type, state, reason, or date updated\n{range.Label}")
            .AutomationId("BtnFilters");

        var bar = Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            repository.Grid(0, 0), filter.Grid(0, 1));
        if (labels.Count == 0) return bar;

        return VStack(4, bar,
            Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
                InboxTheme.SecondaryBody(summary).MaxLines(1).WithTrimmedToolTip()
                    .TextTrimming(TextTrimming.CharacterEllipsis).VAlign(VerticalAlignment.Center).Grid(0, 0),
                Button(Icon(FontIcon(Glyphs.Clear, fontSize: 12)),
                        () => change(new ThreadFilters(Repository: filters.Repository, Query: filters.Query)))
                    .SubtleButton().Size(28, 28).Padding(4)
                    .AutomationName("Clear type, state, and reason").ToolTip("Clear type, state, and reason").Grid(0, 1)));
    }
}
