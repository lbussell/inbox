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

internal static class DetailHeader
{
    public static Element Build(NotificationThread thread, ElementRef<Control> focusRef, InboxActions actions,
        bool compact)
    {
        var title = SubHeading(thread.Title)
            .TextWrapping(TextWrapping.Wrap)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(3)
            .WithTrimmedToolTip()
            .IsTextSelectionEnabled(true)
            .AutomationId("DetailThreadTitle");

        var reference = Body(thread.Reference).SemiBold().MaxLines(1)
            .TextTrimming(TextTrimming.CharacterEllipsis).WithTrimmedToolTip()
            .VAlign(VerticalAlignment.Center);

        var open = Button(Icon(FontIcon(Glyphs.Open, fontSize: 16)), () => ThreadActions.Open(thread, actions.ReportError))
            .SubtleButton().Size(32, 32).Padding(6)
            .Ref(focusRef)
            .AutomationId("BtnOpenGitHub")
            .AutomationName("Open in browser")
            .ToolTip("Open in browser");

        var check = Icon(FontIcon(Glyphs.Check, fontSize: 16));
        Element read = thread.Section == InboxSection.Inbox
            ? Button(compact ? check : HStack(6, check, TextBlock("Mark as read")),
                    () => actions.Move(thread, InboxSection.Read))
                .SubtleButton().MinHeight(32).Padding(compact ? 6 : 10, 5)
                .AutomationName("Mark as read").AutomationId("BtnDetailRead").ToolTip("Mark as read")
            : Empty();
        Element done = thread.Section != InboxSection.Done
            ? Button(HStack(6, Icon(FontIcon(Glyphs.Done, fontSize: 16)), TextBlock("Done")),
                    () => actions.Move(thread, InboxSection.Done))
                .SubtleButton().MinHeight(32).Padding(10, 5)
                .AutomationName("Mark as done").AutomationId("BtnDetailDone").ToolTip("Mark as done")
            : Empty();

        var more = Button(Icon(FontIcon(Glyphs.More, fontSize: 16)), onClick: null)
            .SubtleButton().Size(32, 32).Padding(6)
            .WithFlyout(MenuItems(ThreadActions.BuildMenu(thread, actions, includeMoves: false)))
            .AutomationId("BtnDetailMoreActions")
            .AutomationName("More actions").ToolTip("More actions");

        var meta = Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            reference.Margin(0, 0, 8, 0).Grid(0, 0),
            HStack(4, open, read, done, more).VAlign(VerticalAlignment.Center).Grid(0, 1));

        return VStack(8, meta, title);
    }

    public static Element BuildStatus(NotificationThread thread, ActivitySortOrder order,
        Action<ActivitySortOrder> setSort, bool compact)
    {
        var stateLabel = thread.StateLabel + (thread.Details?.IsLocked == true ? " · Locked" : "");
        var state = HStack(6, Octicons.Subject(thread).VAlign(VerticalAlignment.Center),
            Body(stateLabel).SemiBold().VAlign(VerticalAlignment.Center));

        var checks = thread.Details?.Checks;
        Element checkSummary = checks switch
        {
            CheckStatus.Passed or CheckStatus.Failed =>
                HStack(5, Octicons.Check(checks == CheckStatus.Failed).VAlign(VerticalAlignment.Center),
                    InboxTheme.SecondaryCaption(checks == CheckStatus.Failed ? "Checks failed" : "Checks passed")
                        .VAlign(VerticalAlignment.Center)),
            CheckStatus.Pending => InboxTheme.SecondaryCaption("Checks pending").VAlign(VerticalAlignment.Center),
            _ => Empty(),
        };
        var sortLabel = order == ActivitySortOrder.NewestFirst ? "Newest first" : "Oldest first";
        var sort = DropDownButton(sortLabel, MenuItems(
                RadioMenuItem("Newest first", "TimelineSort", order == ActivitySortOrder.NewestFirst,
                    () => setSort(ActivitySortOrder.NewestFirst)),
                RadioMenuItem("Oldest first", "TimelineSort", order == ActivitySortOrder.Chronological,
                    () => setSort(ActivitySortOrder.Chronological))))
            .MinHeight(32).HAlign(HorizontalAlignment.Right).VAlign(VerticalAlignment.Center)
            .AutomationId("BtnTimelineSortOrder").AutomationName($"{sortLabel}, timeline sort order");

        var status = compact && checks is CheckStatus.Failed or CheckStatus.Passed or CheckStatus.Pending
            ? (Element)VStack(2, state, checkSummary)
            : HStack(16, state, checkSummary);
        return Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            status.VAlign(VerticalAlignment.Center).Grid(0, 0),
            sort.Grid(0, 1));
    }
}
