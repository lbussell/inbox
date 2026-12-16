using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;
using Part = Inbox.UI.Detail.GitHubLinks.Part;

namespace Inbox.UI.Detail;

internal static class DetailHeader
{
    public static Element Build(NotificationThread thread, ElementRef<Control> focusRef, InboxActions actions,
        bool compact)
    {
        var title = Body(thread.Title).FontSize(compact ? 23 : 28)
            .TextWrapping(TextWrapping.Wrap)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(3)
            .WithTrimmedToolTip()
            .Set(text => text.CharacterSpacing = -10)
            .IsTextSelectionEnabled(true)
            .AutomationId("DetailThreadTitle");

        var reference = GitHubLinks.Metadata(
                new Part(thread.Repository, thread.RepositoryUrl, $"Open {thread.Repository} on GitHub", Strong: true),
                new Part($" #{thread.Number}", thread.Url, $"Open {thread.Reference} on GitHub", Muted: true))
            .VAlign(VerticalAlignment.Center)
            .AutomationId("DetailReference");

        var open = Button(Icon(FontIcon(Glyphs.Open, fontSize: 16)), () => ThreadActions.Open(thread, actions.ReportError))
            .SubtleButton().Size(32, 32).Padding(6)
            .Ref(focusRef)
            .AutomationId("BtnOpenGitHub")
            .AutomationName("Open in browser")
            .ToolTip("Open in browser");

        var check = Icon(FontIcon(Glyphs.Check, fontSize: 16));
        Element read = thread.Section == InboxSection.Inbox
            ? Button(HStack(6, check, TextBlock("Mark as read")),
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
            (thread.IsNewThread ? InboxTheme.NewLabel().Margin(0, 0, 8, 0) : Empty()).Grid(0, 0),
            reference.Grid(0, 1));
        var commands = HStack(4, open, read, done, more).VAlign(VerticalAlignment.Center);
        var meta = Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            identity.VAlign(VerticalAlignment.Center).Margin(0, 0, 8, 0).Grid(0, 0), commands.Grid(0, 1));

        return VStack(4, meta, title);
    }

    public static Element BuildStatus(NotificationThread thread, ActivitySortOrder order,
        InboxActions actions, DateTimeOffset now, bool compact)
    {
        var info = thread.Details?.Conversation;
        var state = StatePill(thread);
        var author = Author(thread, info, now, actions.ReportError);
        var checks = Checks(thread, actions.ReportError);
        var setSort = actions.SetSortOrder;
        var sortLabel = order == ActivitySortOrder.NewestFirst ? "Newest first" : "Oldest first";
        var sort = DropDownButton(sortLabel, MenuItems(
                RadioMenuItem("Newest first", "TimelineSort", order == ActivitySortOrder.NewestFirst,
                    () => setSort(ActivitySortOrder.NewestFirst)),
                RadioMenuItem("Oldest first", "TimelineSort", order == ActivitySortOrder.Chronological,
                    () => setSort(ActivitySortOrder.Chronological))))
            .MinHeight(32).HAlign(HorizontalAlignment.Right).VAlign(VerticalAlignment.Center)
            .AutomationId("BtnTimelineSortOrder").AutomationName($"{sortLabel}, timeline sort order");

        var hasBranches = thread.Kind == ThreadKind.PullRequest && info?.Base != null && info.Head != null;
        var opening = Grid(columns: [GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            state.Grid(0, 0), author.VAlign(VerticalAlignment.Center).Grid(0, 1)).VAlign(VerticalAlignment.Center);
        var lines = new List<Element>();
        if (compact)
        {
            lines.Add(opening);
            if (hasBranches) lines.Add(Branches(thread, info!, actions.ReportError, compact));
            lines.Add(Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
                checks.Grid(0, 0), sort.Grid(0, 1)));
        }
        else
        {
            lines.Add(Grid(columns: [GridSize.Star(1), GridSize.Auto, GridSize.Auto], rows: [GridSize.Auto],
                opening.Grid(0, 0), checks.Grid(0, 1), sort.Margin(12, 0, 0, 0).Grid(0, 2)));
            if (hasBranches) lines.Add(Branches(thread, info!, actions.ReportError, compact));
        }
        return VStack(6, lines.ToArray());
    }

    private static Element StatePill(NotificationThread thread)
    {
        var background = thread.State switch
        {
            SubjectState.Open or SubjectState.Reopened => "GitHubOpenStateBrush",
            SubjectState.Merged or SubjectState.Completed => "GitHubMergedStateBrush",
            SubjectState.Closed => "GitHubClosedStateBrush",
            _ => "GitHubNeutralStateBrush",
        };
        var label = thread.State switch
        {
            SubjectState.Unknown => thread.NeedsDetails ? "Loading…" : "Unavailable",
            _ => thread.StateLabel,
        };
        var locked = thread.Details?.IsLocked == true ? " · Locked" : "";
        return Border(HStack(5, Octicons.Subject(thread, 16, onState: true).VAlign(VerticalAlignment.Center),
                Body(label).FontSize(13).SemiBold().Foreground(InboxTheme.OnState).VAlign(VerticalAlignment.Center)))
            .Padding(10, 5).CornerRadius(22).Background(Theme.Ref(background))
            .VAlign(VerticalAlignment.Center)
            .AutomationId("DetailState").AutomationName(thread.StateLabel + locked).ToolTip(thread.StateLabel + locked);
    }

    private static Element Author(NotificationThread thread, ConversationInfo? info, DateTimeOffset now,
        Action<string?> onError)
    {
        if (thread.Details is not { Author: { Length: > 0 } name, CreatedAt: { } created }) return Empty();
        var date = RelativeTime.FormatFullDateTime(created);
        var text = GitHubLinks.Metadata(
            new Part(name, info?.AuthorUrl, $"Open {name} on GitHub", Strong: true),
            new Part(" opened ", Muted: true),
            new Part(RelativeTime.FormatAge(created, now), thread.Url, $"Open {thread.Reference}, opened {date}",
                Muted: true, Tip: date))
            .TextTrimming(TextTrimming.CharacterEllipsis).MaxLines(2)
            .VAlign(VerticalAlignment.Center).AutomationId("DetailAuthor");
        return Grid(columns: [GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            GitHubLinks.Avatar(name, info?.AvatarUrl, 20, info?.AuthorUrl, onError)
                .VAlign(VerticalAlignment.Center).Margin(0, 0, 6, 0).Grid(0, 0),
            text.Grid(0, 1)).Margin(10, 0, 6, 0);
    }

    private static Element Checks(NotificationThread thread, Action<string?> onError)
    {
        var checks = thread.Details?.Checks;
        var label = checks switch
        {
            CheckStatus.Passed => "Checks passed",
            CheckStatus.Failed => "Checks failed",
            CheckStatus.Pending => "Checks pending",
            _ => null,
        };
        if (label == null) return Empty();

        // Both the Octicon and text belong to the same button. The entire
        // rendered control, including the gap between them, activates the link.
        var content = HStack(5,
            (checks == CheckStatus.Pending ? Empty() : Octicons.Check(checks == CheckStatus.Failed))
                .VAlign(VerticalAlignment.Center),
            Body(label).FontSize(13).Foreground(InboxTheme.Muted).VAlign(VerticalAlignment.Center));
        return Button(content, () => ThreadActions.Open(thread.ChecksUrl, onError))
            .SubtleButton().Padding(6, 4).MinHeight(30)
            .HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Center)
            .AutomationId("DetailChecks").AutomationName($"{label}. Open checks on GitHub")
            .ToolTip(thread.ChecksUrl.AbsoluteUri);
    }

    private static Element Branches(NotificationThread thread, ConversationInfo info, Action<string?> onError, bool compact)
    {
        var branches = Grid(columns: [GridSize.Auto, GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            Branch(info.Base!, "Base", onError).MaxWidth(compact ? 130 : 220).Grid(0, 0),
            Body("←").Foreground(InboxTheme.Muted).VAlign(VerticalAlignment.Center)
                .Margin(6, 0).AccessibilityHidden().Grid(0, 1),
            Branch(info.Head!, "Head", onError).Grid(0, 2));
        if (info.Additions is not { } added || info.Deletions is not { } deleted) return branches;
        var changes = Changes(thread, added, deleted, compact, onError);
        return Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            branches.Grid(0, 0), changes.Margin(10, 0, 0, 0).Grid(0, 1));
    }

    private static Element Branch(BranchReference branch, string role, Action<string?> onError)
    {
        var text = Caption(branch.Label).FontFamily("Cascadia Mono, Consolas")
            .TextWrapping(TextWrapping.NoWrap).TextTrimming(TextTrimming.CharacterEllipsis)
            .Foreground(Theme.PrimaryText);
        var accessible = $"{role} branch {branch.Label}";
        Element name = branch.Url == null ? Border(text).CornerRadius(5).Padding(7, 4).AutomationName(accessible) :
            Button(text, () => ThreadActions.Open(branch.Url, onError)).SubtleButton().MinHeight(26).Padding(7, 3)
                .CornerRadius(6).BorderThickness(0)
                .AutomationName(accessible);
        return name.Background(InboxTheme.CodeFill).HAlign(HorizontalAlignment.Left)
            .AutomationId($"Detail{role}Branch")
            .ToolTip(branch.Url?.AbsoluteUri ?? branch.Label);
    }

    private static Element Changes(NotificationThread thread, int added, int deleted, bool compact, Action<string?> onError)
    {
        var bars = new List<Element>();
        var total = (double)added + deleted;
        if (!compact && total > 0)
        {
            // A fractional block stays neutral instead of overstating a small deletion.
            var green = (int)(5.0 * added / total);
            var red = (int)(5.0 * deleted / total);
            for (var i = 0; i < 5; i++)
            {
                var color = i < green ? InboxTheme.Open : i < green + red ? InboxTheme.Closed : InboxTheme.Outline;
                bars.Add(Border(Empty()).Size(7, 8).CornerRadius(1).Background(color));
            }
        }
        var diff = HStack(5,
            Caption($"+{added:N0}").SemiBold().Foreground(InboxTheme.Open),
            Caption($"−{deleted:N0}").SemiBold().Foreground(InboxTheme.Closed),
            HStack(2, bars.ToArray()).VAlign(VerticalAlignment.Center));
        return Button(diff, () => ThreadActions.Open(thread.FilesUrl, onError)).SubtleButton().MinHeight(26)
            .Padding(6, 3).AutomationId("DetailChanges")
            .AutomationName($"{added:N0} additions, {deleted:N0} deletions. View changed files")
            .ToolTip("View changed files on GitHub");
    }
}
