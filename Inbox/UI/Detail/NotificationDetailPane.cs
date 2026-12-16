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

internal sealed record NotificationDetailPaneProps(
    NotificationThread? Thread,
    INotificationService Service,
    bool IsNarrowLayout,
    bool CompactCommands,
    ActivitySortOrder SortOrder,
    DateTimeOffset Now,
    ElementRef<Control> DetailFocusRef,
    InboxActions Actions);

internal sealed class NotificationDetailPane : Component<NotificationDetailPaneProps>
{
    public override Element Render()
    {
        var p = Props;
        if (p.Thread is not { } thread)
            return VStack(10,
                InboxTheme.Glyph(Glyphs.Inbox, 32, Theme.SecondaryText).HAlign(HorizontalAlignment.Center),
                Body("Select an issue or pull request").Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.Wrap).TextAlignment(TextAlignment.Center))
                .Center().Padding(32);

        var pad = p.IsNarrowLayout ? 16.0 : 24.0;
        var header = Border(VStack(12,
                DetailHeader.Build(thread, p.DetailFocusRef, p.Actions, p.CompactCommands),
                DetailHeader.BuildStatus(thread, p.SortOrder, p.Actions.SetSortOrder, p.CompactCommands))
                .MaxWidth(ActivityTimeline.ColumnMaxWidth)
                .HAlign(HorizontalAlignment.Stretch))
            .Padding(pad, 16, pad, 12);

        var body = Component<Conversation, NotificationDetailPaneProps>(p)
            .WithKey($"{thread.Id}-{thread.LastActivityAt.UtcTicks}");
        return Grid(columns: [GridSize.Star(1)], rows: [GridSize.Auto, GridSize.Auto, GridSize.Star(1)],
            header.Grid(0, 0),
            Border(Empty()).Height(1).Background(Theme.DividerStroke).Grid(1, 0),
            body.Grid(2, 0));
    }
}

internal sealed class Conversation : Component<NotificationDetailPaneProps>
{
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
            [p.Service, thread.Id, cursor ?? "", retry]);
        var page = resource is AsyncValue<TimelinePage>.Data data ? data.Value : cursor == null ? cached : null;
        var events = UseMemo(() =>
        {
            var items = prior.Current.Concat(page?.Events ?? []).DistinctBy(e => e.Id);
            return (p.SortOrder == ActivitySortOrder.NewestFirst
                ? items.OrderByDescending(a => a.Timestamp)
                : items.OrderBy(a => a.Timestamp)).ToArray();
        }, page, p.SortOrder);
        var entries = UseMemo(() => ActivityTimeline.BuildEntries(events, p.Now), events, p.Now.Date);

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
        var timeline = ActivityTimeline.Build(thread, entries, p.IsNarrowLayout ? 16 : 24, p.Actions.ReportError);
        return p.SortOrder == ActivitySortOrder.NewestFirst
            ? Grid(columns: [GridSize.Star(1)], rows: [GridSize.Star(1), GridSize.Auto],
                timeline.Grid(0, 0), feedback.Grid(1, 0))
            : Grid(columns: [GridSize.Star(1)], rows: [GridSize.Auto, GridSize.Star(1)],
                feedback.Grid(0, 0), timeline.Grid(1, 0));
    }
}
