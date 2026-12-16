using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal sealed record ThreadListProps(
    InboxList List,
    string? SelectedThreadId,
    bool IsNarrowLayout,
    bool CanLoadEarlier,
    DateTimeOffset Now,
    ElementRef<ListView> ListRef,
    InboxActions Actions);

internal sealed class ThreadList : Component<ThreadListProps>
{
    public override Element Render()
    {
        var p = Props;
        var rows = p.List.Rows;
        var tracker = UseMemo(() => new Viewport());
        tracker.Current = p;
        var selectedIndex = -1;
        if (!p.IsNarrowLayout && p.SelectedThreadId != null)
        {
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Thread?.Id != p.SelectedThreadId) continue;
                selectedIndex = i;
                break;
            }
        }

        var listView = ListView(
                rows,
                keySelector: row => row.Key,
                viewBuilder: (row, _) => row.Thread is { } thread
                    ? ThreadRow.Build(thread, p.Now, p.Actions)
                    : Header(row.Group, p.List.Collapsed.HasFlag(row.Group.Group), p.Actions)) with
            {
                SelectionMode = p.IsNarrowLayout ? ListViewSelectionMode.None : ListViewSelectionMode.Single,
                SelectedIndex = selectedIndex,
                OnSelectedIndexChanged = idx =>
                {
                    if (!p.IsNarrowLayout && idx >= 0 && idx < rows.Count &&
                        rows[idx].Thread is { } thread && thread.Id != p.SelectedThreadId)
                        p.Actions.SelectThread(thread.Id);
                },
                OnItemClick = row =>
                {
                    if (p.IsNarrowLayout && row?.Thread is { } thread) p.Actions.SelectThread(thread.Id);
                },
            };

        return listView.Ref(p.ListRef)
            .OnMount(el => tracker.Attach((ListView)el))
            .OnUnmount(_ => tracker.Detach())
            .Padding(4, 4, 4, 8)
            .AutomationId("NotificationListView")
            .AutomationName("GitHub notifications");
    }

    private static Element Header(ThreadGroup group, bool collapsed, InboxActions actions)
    {
        var action = collapsed ? "Expand" : "Collapse";
        var count = group.Threads.Count;
        var content = HStack(8,
            Icon(FontIcon(collapsed ? Glyphs.ChevronRight : Glyphs.ChevronDown, fontSize: 12)),
            Body(group.Label).SemiBold(),
            InboxTheme.SecondaryCaption($"{count:N0}").VAlign(VerticalAlignment.Center));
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
            .AutomationName($"{action} {group.Label}, {InboxSelectors.CountLabel(count)}")
            .AutomationId($"Group_{group.Group}")
            .WithKey($"group-{group.Group}");
    }

    // Wait for scrolling to settle. Native virtualization can create containers
    // several screens ahead, so use actual viewport indices instead of Loaded.
    private sealed class Viewport
    {
        public ThreadListProps Current { get; set; } = null!;
        private ListView? _list;
        private DispatcherQueueTimer? _timer;
        private (InboxList List, int First, int Last, bool More) _lastLayout;

        public void Attach(ListView list)
        {
            _list = list;
            _timer = list.DispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(120);
            _timer.IsRepeating = false;
            _timer.Tick += OnSettled;
            list.LayoutUpdated += OnLayout;
            OnLayout(null, null);
        }

        public void Detach()
        {
            if (_timer != null)
            {
                _timer.Stop();
                _timer.Tick -= OnSettled;
            }
            if (_list != null) _list.LayoutUpdated -= OnLayout;
            _timer = null;
            _list = null;
        }

        private void OnLayout(object? sender, object? args)
        {
            if (_list?.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex < 0) return;
            var next = (Current.List, panel.FirstVisibleIndex, panel.LastVisibleIndex, Current.CanLoadEarlier);
            if (_lastLayout == next) return;
            var (previous, first, _, _) = _lastLayout;
            _lastLayout = next;
            _timer!.Stop();

            // Reactor can replace ItemsSource for a large change. An older
            // GitHub page can also add updated threads above the viewport.
            // Restore by key if the ListView reset to the top.
            var rows = Current.List.Rows;
            if (first > 0 && panel.FirstVisibleIndex == 0 && first < previous.Rows.Count &&
                (rows.Count > previous.Rows.Count || previous.Collapsed != Current.List.Collapsed) &&
                _list.Items.Count == rows.Count)
            {
                var anchor = previous.Rows[first].Key;
                for (var i = 0; i < rows.Count; i++)
                {
                    if (rows[i].Key != anchor) continue;
                    _list.ScrollIntoView(_list.Items[i], ScrollIntoViewAlignment.Leading);
                    break;
                }
            }
            _timer.Start();
        }

        private void OnSettled(DispatcherQueueTimer timer, object args)
        {
            var (list, first, last, more) = _lastLayout;
            if (first < 0 || last < first || list != Current.List || _list?.IsLoaded != true) return;
            var rows = list.Rows;
            var nearby = new List<NotificationThread>();
            for (var i = Math.Max(0, first - 2); i <= Math.Min(last + 3, rows.Count - 1); i++)
                if (rows[i].Thread is { NeedsDetails: true } thread) nearby.Add(thread);
            if (nearby.Count > 0) Current.Actions.LoadDetails(nearby);
            if (more && last + 3 >= rows.Count) Current.Actions.ShowEarlier();
        }
    }
}
