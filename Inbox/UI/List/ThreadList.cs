using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal sealed record ThreadListProps(
    InboxList List,
    ThreadFilters Filters,
    string? SelectedThreadId,
    bool IsNarrowLayout,
    double TextScale,
    DateTimeOffset Now,
    ElementRef<ListView> ListRef,
    InboxActions Actions);

internal sealed class ThreadList : Component<ThreadListProps>
{
    public override Element Render()
    {
        var viewport = UseMemo(() => new ThreadViewport());
        var p = Props;
        return XamlHost(viewport.Create, _ => viewport.Update(p), nameof(ThreadList))
            .Ref(p.ListRef)
            .OnUnmount(_ => viewport.Dispose())
            .AutomationId("NotificationListView")
            .AutomationName("GitHub notifications");
    }

    internal static Element Header(ThreadGroup group, bool collapsed, InboxActions actions)
    {
        var action = collapsed ? "Expand" : "Collapse";
        var count = group.Threads.Count;
        var quantity = group.IsLoading ? "Loading…" : $"{count:N0}";
        var description = group.IsLoading ? "loading notifications" : InboxSelectors.CountLabel(count);
        var content = HStack(8,
            Icon(FontIcon(collapsed ? Glyphs.ChevronRight : Glyphs.ChevronDown, fontSize: 12)),
            Body(group.Label).SemiBold(),
            InboxTheme.SecondaryBody(quantity).VAlign(VerticalAlignment.Center));
        return Button(content, () => actions.ToggleGroup(group.Group))
            .SubtleButton()
            // The ListViewItem supplies the full-row hover. Keep the native
            // button's focus rectangle without drawing a second fill inside it.
            .Resources(r => r
                .Set("SubtleButtonBackgroundPointerOver", "transparent")
                .Set("SubtleButtonBackgroundPressed", "transparent")
                .Set("SubtleButtonBorderBrushPointerOver", "transparent")
                .Set("SubtleButtonBorderBrushPressed", "transparent"))
            .Set(button => button.HorizontalContentAlignment = HorizontalAlignment.Left)
            .HAlign(HorizontalAlignment.Stretch)
            .Padding(4, 6)
            .MinHeight(32)
            .ToolTip($"{action} {group.Label}")
            .AutomationName($"{action} {group.Label}, {description}")
            .AutomationId($"Group_{group.Group}")
            .WithKey($"group-{group.Group}");
    }
}
