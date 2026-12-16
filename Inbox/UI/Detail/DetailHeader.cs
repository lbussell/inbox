using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Run = Microsoft.UI.Xaml.Documents.Run;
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

        var reference = Body("").SemiBold().TextWrapping(TextWrapping.Wrap)
            .VAlign(VerticalAlignment.Center)
            .AutomationId("DetailReference")
            .Set(text =>
            {
                if (Equals(text.Tag, thread.Url)) return;
                text.Tag = thread.Url;
                text.Inlines.Clear();
                text.Inlines.Add(GitHubLinks.Text(thread.Repository, thread.RepositoryUrl, $"Open {thread.Repository} on GitHub"));
                text.Inlines.Add(new Run { Text = " " });
                text.Inlines.Add(GitHubLinks.Text($"#{thread.Number}", thread.Url, $"Open {thread.Reference} on GitHub"));
            });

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

        var identity = Grid(columns: [GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            (thread.IsNewThread ? InboxTheme.UnreadLabel(thread.NewLabel).Margin(0, 0, 8, 0) : Empty()).Grid(0, 0),
            reference.Grid(0, 1));
        var commands = HStack(4, open, read, done, more).VAlign(VerticalAlignment.Center);
        var meta = Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            identity.VAlign(VerticalAlignment.Center).Margin(0, 0, 8, 0).Grid(0, 0), commands.Grid(0, 1));

        return VStack(8, meta, title);
    }

    public static Element BuildStatus(NotificationThread thread, ActivitySortOrder order,
        Action<ActivitySortOrder> setSort, bool compact)
    {
        var stateLabel = thread.StateLabel + (thread.Details?.IsLocked == true ? " · Locked" : "");
        var state = HStack(6, Octicons.Subject(thread).VAlign(VerticalAlignment.Center),
            Body(stateLabel).SemiBold().VAlign(VerticalAlignment.Center));

        var checks = thread.Details?.Checks;
        var checkLabel = checks switch
        {
            CheckStatus.Passed => "Checks passed",
            CheckStatus.Failed => "Checks failed",
            CheckStatus.Pending => "Checks pending",
            _ => null,
        };
        var hasIcon = checks is CheckStatus.Passed or CheckStatus.Failed;
        Element checkSummary = checkLabel == null ? Empty() :
            Grid(columns: [GridSize.Auto], rows: [GridSize.Auto],
                HyperlinkButton(checkLabel, thread.ChecksUrl).TextLink()
                    .Set(link => link.Padding = new Thickness(hasIcon ? 22 : 0, 4, 0, 4))
                    .AutomationId("DetailChecks")
                    .AutomationName($"{checkLabel}. Open checks on GitHub")
                    .ToolTip(thread.ChecksUrl.AbsoluteUri).Grid(0, 0),
                (hasIcon ? Octicons.Check(checks == CheckStatus.Failed)
                    .HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Center)
                    .IsHitTestVisible(false) : Empty()).Grid(0, 0));
        var sortLabel = order == ActivitySortOrder.NewestFirst ? "Newest first" : "Oldest first";
        var sort = DropDownButton(sortLabel, MenuItems(
                RadioMenuItem("Newest first", "TimelineSort", order == ActivitySortOrder.NewestFirst,
                    () => setSort(ActivitySortOrder.NewestFirst)),
                RadioMenuItem("Oldest first", "TimelineSort", order == ActivitySortOrder.Chronological,
                    () => setSort(ActivitySortOrder.Chronological))))
            .MinHeight(32).HAlign(HorizontalAlignment.Right).VAlign(VerticalAlignment.Center)
            .AutomationId("BtnTimelineSortOrder").AutomationName($"{sortLabel}, timeline sort order");

        var status = compact && checkLabel != null
            ? (Element)VStack(2, state, checkSummary)
            : HStack(16, state, checkSummary);
        return Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            status.VAlign(VerticalAlignment.Center).Grid(0, 0),
            sort.Grid(0, 1));
    }
}
