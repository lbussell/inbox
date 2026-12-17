using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Reactor.Layout;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal static class DetailHeader
{
    public static Element Build(NotificationThread thread, ElementRef<Control> focusRef, InboxActions actions,
        DetailLayout layout)
    {
        var compact = layout.Compact;
        var title = Subtitle(thread.Title)
            .FontSize(ThemeResource.Get("SubtitleTextBlockFontSize", 20.0)).SemiBold()
            .TextWrapping(TextWrapping.Wrap)
            .TextTrimming(TextTrimming.CharacterEllipsis)
            .MaxLines(layout.TitleLines)
            .WithTrimmedToolTip()
            .IsTextSelectionEnabled(true)
            .AutomationId("DetailThreadTitle");

        var reference = Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
                GitHubLinks.Metadata(thread.Repository, thread.RepositoryUrl, $"Open {thread.Repository} on GitHub",
                    actions.ReportError, strong: true).AutomationId("DetailRepository").Grid(0, 0),
                GitHubLinks.Metadata($"#{thread.Number}", thread.Url, $"Open {thread.Reference} on GitHub",
                    actions.ReportError).Margin(4, 0, 0, 0).AutomationId("DetailNumber").Grid(0, 1))
            .HAlign(HorizontalAlignment.Left)
            .VAlign(VerticalAlignment.Center)
            .AutomationId("DetailReference").AutomationName(thread.Reference);

        var open = Button(Icon(FontIcon(Glyphs.Open, fontSize: 16)), () => ThreadActions.Open(thread, actions.ReportError))
            .BrowserLink().SubtleButton().Size(32, 32).Padding(6)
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
        var doneIcon = Icon(FontIcon(Glyphs.Done, fontSize: 16));
        var done = Button(compact ? doneIcon : HStack(6, doneIcon, TextBlock("Done")),
                () => actions.Move(thread, InboxSection.Done))
            .SubtleButton().MinHeight(32).Padding(compact ? 6 : 10, 5)
            .AutomationName("Mark as done").AutomationId("BtnDetailDone").ToolTip("Mark as done");
        if (compact) done = done.Size(32, 32);

        var more = Button(Icon(FontIcon(Glyphs.More, fontSize: 16)), onClick: null)
            .SubtleButton().Size(32, 32).Padding(6)
            .WithFlyout(MenuItems(ThreadActions.BuildMenu(thread, actions, includeMoves: false)))
            .AutomationId("BtnDetailMoreActions")
            .AutomationName("More actions").ToolTip("More actions");

        var identity = Grid(columns: [GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            (thread.IsNewThread ? InboxTheme.NewLabel().Margin(0, 0, 8, 0) : Empty()).Grid(0, 0),
            reference.Grid(0, 1));
        var commands = HStack(4, open, read, thread.Section == InboxSection.Done ? Empty() : done, more)
            .HAlign(HorizontalAlignment.Right).VAlign(VerticalAlignment.Center);
        var meta = Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            identity.VAlign(VerticalAlignment.Center).Margin(0, 0, 8, 0).Grid(0, 0), commands.Grid(0, 1));

        return VStack(4, meta, title);
    }

    public static Element BuildStatus(NotificationThread thread, ActivitySortOrder order,
        InboxActions actions, DateTimeOffset now, DetailLayout layout)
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
        if (layout.Compact)
        {
            lines.Add(opening);
            if (hasBranches) lines.Add(Branches(thread, info!, actions.ReportError, layout));
            lines.Add(Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
                checks.Grid(0, 0), sort.Grid(0, 1)));
        }
        else
        {
            lines.Add(Grid(columns: [GridSize.Star(1), GridSize.Auto, GridSize.Auto], rows: [GridSize.Auto],
                opening.Grid(0, 0), checks.Grid(0, 1), sort.Margin(12, 0, 0, 0).Grid(0, 2)));
            if (hasBranches) lines.Add(Branches(thread, info!, actions.ReportError, layout));
        }
        return VStack(8, lines.ToArray());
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
        var locked = thread.Details?.IsLocked == true ? ", locked" : "";
        const double iconSize = 16;
        const double minHeight = 32;
        static Thickness PillPadding(double radius) => new(radius - iconSize / 2, 4, 12, 4);
        return Border(HStack(6, Octicons.Subject(thread, iconSize, onState: true).VAlign(VerticalAlignment.Center),
                Body(label).SemiBold().Foreground(InboxTheme.OnState).VAlign(VerticalAlignment.Center)))
            .Padding(PillPadding(minHeight / 2)).MinHeight(minHeight)
            .CornerRadius(minHeight / 2).Background(Theme.Ref(background))
            // Center the icon in the left semicircle as text scaling changes the pill height.
            .OnSizeChanged((sender, args) =>
            {
                if (args.NewSize.Height == args.PreviousSize.Height) return;
                var pill = (Border)sender;
                var radius = Math.Max(minHeight, args.NewSize.Height) / 2;
                pill.CornerRadius = new CornerRadius(radius);
                pill.Padding = PillPadding(radius);
            })
            .VAlign(VerticalAlignment.Center)
            .AutomationId("DetailState").AutomationName(thread.StateLabel + locked).ToolTip(thread.StateLabel + locked);
    }

    private static Element Author(NotificationThread thread, ConversationInfo? info, DateTimeOffset now,
        Action<string?> onError)
    {
        if (thread.Details is not { Author: { Length: > 0 } name, CreatedAt: { } created }) return Empty();
        var date = RelativeTime.FormatFullDateTime(created);
        var text = FlexRow(
            GitHubLinks.Metadata(name, info?.AuthorUrl, $"Open {name} on GitHub", onError, strong: true)
                .AutomationId("DetailAuthor"),
            GitHubLinks.Caption($"opened {RelativeTime.FormatAge(created, now)}")
                .TextWrapping(TextWrapping.Wrap).ToolTip(date).AutomationId("DetailOpened"))
            with { Wrap = FlexWrap.Wrap, AlignItems = FlexAlign.Baseline, ColumnGap = 4 };
        return Grid(columns: [GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            GitHubLinks.Avatar(name, info?.AvatarUrl, 24, info?.AuthorUrl, onError)
                .VAlign(VerticalAlignment.Center).Margin(0, 0, 8, 0).Grid(0, 0),
            text.VAlign(VerticalAlignment.Center).Grid(0, 1)).Margin(12, 0, 8, 0);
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
        var content = HStack(6,
            (checks == CheckStatus.Pending ? Empty() : Octicons.Check(checks == CheckStatus.Failed))
                .VAlign(VerticalAlignment.Center),
            Body(label).VAlign(VerticalAlignment.Center));
        return Button(content, () => ThreadActions.Open(thread.ChecksUrl, onError))
            .BrowserLink().SubtleButton().Padding(8, 4).MinHeight(32)
            .HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Center)
            .AutomationId("DetailChecks").AutomationName($"{label}. Open checks on GitHub")
            .ToolTip(thread.ChecksUrl.AbsoluteUri);
    }

    private static Element Branches(NotificationThread thread, ConversationInfo info, Action<string?> onError,
        DetailLayout layout)
    {
        var branches = Grid(columns: [GridSize.Auto, GridSize.Auto, GridSize.Star(1)], rows: [GridSize.Auto],
            Branch(info.Base!, "Base", onError).MaxWidth(layout.BaseBranchWidth).Grid(0, 0),
            Body("←").VAlign(VerticalAlignment.Center)
                .Margin(8, 0).AccessibilityHidden().Grid(0, 1),
            Branch(info.Head!, "Head", onError).Grid(0, 2));
        if (info.Additions is not { } added || info.Deletions is not { } deleted) return branches;
        var changes = Changes(thread, added, deleted, layout.Compact, onError);
        return Grid(columns: [GridSize.Star(1), GridSize.Auto], rows: [GridSize.Auto],
            branches.Grid(0, 0), changes.Margin(10, 0, 0, 0).Grid(0, 1));
    }

    private static Element Branch(BranchReference branch, string role, Action<string?> onError)
    {
        var text = Body(branch.Label).FontFamily(InboxTheme.Monospace)
            .TextWrapping(TextWrapping.NoWrap).TextTrimming(TextTrimming.CharacterEllipsis)
            .Foreground(Theme.PrimaryText);
        var accessible = $"{role} branch {branch.Label}";
        Element name = branch.Url == null
            ? Border(text).CornerRadius(InboxTheme.ControlCornerRadius).Padding(8, 4).Background(Theme.SubtleFill)
                .AutomationName(accessible)
            : Button(text, () => ThreadActions.Open(branch.Url, onError)).BrowserLink().MinHeight(32).Padding(8, 4)
                .AutomationName(accessible).UnderlineOnHover();
        return name.HAlign(HorizontalAlignment.Left).VAlign(VerticalAlignment.Center)
            .AutomationId($"Detail{role}Branch")
            .ToolTip(branch.Url == null ? branch.Label : $"{branch.Label}\n{branch.Url.AbsoluteUri}");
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
                var color = i < green ? InboxTheme.Open : i < green + red ? InboxTheme.Closed : Theme.ControlStrokeSecondary;
                bars.Add(Border(Empty()).Size(7, 8).CornerRadius(1).Background(color));
            }
        }
        var diff = HStack(5,
            Body($"+{added:N0}").SemiBold().Foreground(InboxTheme.Open),
            Body($"−{deleted:N0}").SemiBold().Foreground(InboxTheme.Closed),
            HStack(2, bars.ToArray()).VAlign(VerticalAlignment.Center));
        return Button(diff, () => ThreadActions.Open(thread.FilesUrl, onError)).BrowserLink().SubtleButton().MinHeight(32)
            .Padding(8, 4).AutomationId("DetailChanges")
            .AutomationName($"{added:N0} additions, {deleted:N0} deletions. View changed files")
            .ToolTip("View changed files on GitHub");
    }
}
