using Inbox.Models;
using Inbox.Services;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hooks;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Detail;

internal readonly record struct DetailLayout(bool Compact, int TitleLines, double BaseBranchWidth, double BadgeSize)
{
    public static DetailLayout For(double width, double height, double textScale)
    {
        // Preserve room for the timeline in short windows with enlarged text.
        // The title and branch tooltips retain their complete text.
        var compact = width < 600 * textScale;
        var lines = (height / textScale) switch { < 320 => 1, < 420 => 2, _ => 3 };
        // Body text uses a 20 DIP line. Match the first line plus its 4 DIP
        // vertical insets, with a minimum of 32 for the Open button.
        var badge = Math.Max(32, 8 + 20 * textScale);
        return new(compact, lines, compact ? Math.Min(220, 130 * textScale) : 220, badge);
    }
}

internal sealed record NotificationDetailPaneProps(
    NotificationThread? Thread,
    INotificationService Service,
    long ConversationRevision,
    bool IsNarrowLayout,
    DetailLayout Layout,
    ActivitySortOrder SortOrder,
    DateTimeOffset Now,
    ElementRef<Control> DetailFocusRef,
    InboxActions Actions);

internal sealed class NotificationDetailPane : Component<NotificationDetailPaneProps>
{
    public override Element Render()
    {
        var p = Props;
        var panes = UseMemo(() => new RecentConversations(), p.Service, p.ConversationRevision, p.Thread?.Section);
        if (p.Thread is not { } thread)
            return VStack(10,
                InboxTheme.Glyph(Glyphs.Inbox, 32, Theme.SecondaryText).HAlign(HorizontalAlignment.Center),
                Body("Select an issue or pull request").Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.Wrap).TextAlignment(TextAlignment.Center))
                .Center().Padding(32);

        var pad = p.IsNarrowLayout ? 16.0 : 24.0;
        var header = Border(VStack(8,
                DetailHeader.Build(thread, p.DetailFocusRef, p.Actions, p.Layout),
                DetailHeader.BuildStatus(thread, p.SortOrder, p.Actions, p.Now, p.Layout))
                .MaxWidth(ActivityTimeline.ColumnMaxWidth)
                .HAlign(HorizontalAlignment.Stretch))
            .Padding(pad, 12, pad, 12);

        return Grid(columns: [GridSize.Star(1)], rows: [GridSize.Auto, GridSize.Auto, GridSize.Star(1)],
            header.Grid(0, 0),
            Border(Empty()).Height(1).Background(Theme.DividerStroke).Grid(1, 0),
            panes.Show(p).Grid(2, 0));
    }

    // Recreating the virtualized rows and Markdown of a loaded timeline can
    // cost more than a frame. Keep just the last two views in stable slots so
    // going back also preserves the reader's scroll position.
    private sealed class RecentConversations
    {
        private readonly NotificationDetailPaneProps?[] _slots = new NotificationDetailPaneProps?[2];
        private int _active;

        public Element Show(NotificationDetailPaneProps next)
        {
            if (_slots[_active]?.Thread is { } previous && previous.Id != next.Thread!.Id)
            {
                // Let the service retain unfinished requests. No need to build
                // their UI offscreen if the reader has already moved on.
                if (next.Service.GetCachedConversation(previous) == null) _slots[_active] = null;
                _active = 1 - _active;
            }
            _slots[_active] = next;
            return Grid(columns: [GridSize.Star(1)], rows: [GridSize.Star(1)], Slot(0), Slot(1));
        }

        private Element Slot(int index)
        {
            if (_slots[index] is not { Thread: { } thread } view) return Empty();
            var conversation = Component<Conversation, NotificationDetailPaneProps>(view)
                .WithKey($"{view.ConversationRevision}-{thread.Id}-{thread.LastActivityAt.UtcTicks}");
            return Border(conversation).IsVisible(index == _active);
        }
    }
}

internal sealed class Conversation : Component<NotificationDetailPaneProps>
{
    // The service owns retention. A process-wide Reactor query must not revive
    // an old page after an account change, a notification, or a manual refresh.
    private static readonly ResourceOptions Options = new(CacheTime: TimeSpan.Zero);

    public override Element Render()
    {
        var p = Props;
        var thread = p.Thread!;
        var (cursor, setCursor) = UseState<string?>(null);
        var (retry, bumpRetry) = UseReducer(0);
        var prior = UseRef<IReadOnlyList<ActivityEvent>>([]);
        var cached = UseMemo(() => p.Service.GetCachedConversation(thread), p.Service, thread.Id, thread.LastActivityAt);
        var resource = UseResource(
            ct => cursor == null && cached != null
                ? Task.FromResult(cached) : p.Service.GetTimelineAsync(thread, cursor, ct),
            [p.Service, p.ConversationRevision, thread.Id, thread.LastActivityAt.UtcTicks, cursor ?? "", retry], Options);
        var page = resource is AsyncValue<TimelinePage>.Data data ? data.Value : cursor == null ? cached : null;
        var events = UseMemo(() =>
        {
            var items = prior.Current.Concat(page?.Events ?? []).DistinctBy(e => e.Id);
            return (p.SortOrder == ActivitySortOrder.NewestFirst
                ? items.OrderByDescending(a => a.Timestamp)
                : items.OrderBy(a => a.Timestamp)).ToArray();
        }, page, p.SortOrder);
        var entries = UseMemo(() => TimelineEntry.Build(thread, events, p.Now),
            events, p.Now.Date, thread.Section, thread.LastReadAt?.UtcTicks ?? 0, thread.IsNewThread);

        Element feedback;
        if (resource is AsyncValue<TimelinePage>.Error error)
        {
            feedback = VStack(8,
                (InfoBar("Couldn’t load the conversation", error.Exception.Message) with
                {
                    Severity = InfoBarSeverity.Error, IsOpen = true, IsClosable = false,
                }),
                Button("Retry", () => bumpRetry(n => n + 1)).AutomationId("BtnTimelineRetry"))
                .Padding(16);
        }
        else if (page is null)
        {
            feedback = ProgressRing().Size(24, 24).Center().Margin(16).AutomationName("Loading conversation");
        }
        else if (page.EarlierCursor is { } before)
        {
            feedback = Button("Load earlier activity", () =>
                {
                    prior.Current = events;
                    setCursor(before);
                })
                .HAlign(HorizontalAlignment.Center).Margin(8).AutomationId("BtnEarlierActivity");
        }
        else
        {
            feedback = Empty();
        }

        if (events.Length == 0) return feedback.VAlign(VerticalAlignment.Top);
        var timeline = Component<ActivityTimeline, ActivityTimelineProps>(
            new ActivityTimelineProps(thread, entries, p.IsNarrowLayout ? 16 : 24, p.Layout.BadgeSize,
                p.Actions.ReportError));
        return p.SortOrder == ActivitySortOrder.NewestFirst
            ? Grid(columns: [GridSize.Star(1)], rows: [GridSize.Star(1), GridSize.Auto],
                timeline.Grid(0, 0), feedback.Grid(1, 0))
            : Grid(columns: [GridSize.Star(1)], rows: [GridSize.Auto, GridSize.Star(1)],
                feedback.Grid(0, 0), timeline.Grid(1, 0));
    }
}
