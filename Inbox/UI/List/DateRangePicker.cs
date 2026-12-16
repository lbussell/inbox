using Inbox.Models;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal static class DateRangePicker
{
    public static Element Build(NotificationRange range, DateTimeOffset now, bool enabled,
        Action<NotificationRange> apply, Action edit)
    {
        var options = new[] { Period.Today, Period.Yesterday, Period.Last7Days, Period.Last30Days, Period.Last90Days };
        var items = options.Select(period => new NotificationRange(period))
            .Select(item => (MenuFlyoutItemBase)RadioMenuItem(item.Label, "DateRange", range == item, () => apply(item)))
            .Append(MenuSeparator())
            .Append(MenuItem("Custom dates…", edit))
            .ToArray();
        var (from, through) = range.Dates(DateOnly.FromDateTime(now.LocalDateTime));
        var label = Caption(range.Label).SemiBold().MaxLines(1).TextTrimming(TextTrimming.CharacterEllipsis);
        return Button(HStack(6,
                Icon(FontIcon(Glyphs.Calendar, fontSize: 14)), label,
                Icon(FontIcon(Glyphs.ChevronDown, fontSize: 10))), onClick: null)
            .WithFlyout(MenuItems(items))
            .IsEnabled(enabled)
            .SubtleButton().Padding(6, 4).Margin(-6, 0, 0, 0)
            .HAlign(HorizontalAlignment.Left).MinHeight(30)
            .ToolTip($"Updated {from:d} – {through:d}")
            .AutomationId("BtnDateRange")
            .AutomationName($"Filter by last update, {range.Label}");
    }
}

internal sealed record CustomDatesProps(NotificationRange Initial, DateOnly Today,
    Action<NotificationRange> Apply, Action Cancel);

internal sealed class CustomDates : Component<CustomDatesProps>
{
    public override Element Render()
    {
        var p = Props;
        var dates = p.Initial.Dates(p.Today);
        var (start, setStart) = UseState<DateOnly?>(dates.First);
        var (end, setEnd) = UseState<DateOnly?>(dates.Last);
        var invalid = start > end;

        static DateTimeOffset Local(DateOnly day) => new(day.ToDateTime(new TimeOnly(12, 0)));

        Element Field(string name, DateOnly? value, Action<DateOnly?> change) =>
            (CalendarDatePicker(value.HasValue ? Local(value.Value) : (DateTimeOffset?)null,
                next => change(next == null ? null : DateOnly.FromDateTime(next.Value.DateTime))) with
            {
                Header = name,
                MaxDate = Local(p.Today),
            }).MinWidth(0).HAlign(HorizontalAlignment.Stretch).AutomationId($"Date{name}").AutomationName(name);

        var pickers = Grid(columns: [GridSize.Star(1), GridSize.Star(1)], rows: [GridSize.Auto],
            Field("From", start, setStart).Margin(0, 0, 4, 0).Grid(0, 0),
            Field("Through", end, setEnd).Margin(4, 0, 0, 0).Grid(0, 1));
        var actions = HStack(8, Button("Apply", () => p.Apply(new NotificationRange(Period.Custom, start, end)))
                .IsEnabled(start != null && end != null && !invalid)
                .AccentButton().AutomationId("BtnApplyDates"),
            Button("Cancel", p.Cancel).AutomationId("BtnCancelDates")).HAlign(HorizontalAlignment.Right);

        return VStack(8, pickers, invalid
            ? Caption("Choose an end date on or after the start date.").TextWrapping(TextWrapping.Wrap)
            : Empty(), actions);
    }
}
