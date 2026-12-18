using System.Collections.ObjectModel;
using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hosting;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.List;

internal sealed record ThreadListProps(
    InboxList List,
    string? SelectedThreadId,
    bool IsNarrowLayout,
    DateTimeOffset Now,
    ElementRef<ListView> ListRef,
    InboxActions Actions,
    bool HasEarlier,
    bool IsRefreshing);

internal sealed class ThreadList : Component<ThreadListProps>
{
    public override Element Render()
    {
        var p = Props;
        var source = UseMemo(() => new ThreadItems());
        return XamlHost(source.CreateList, list => source.Update((ListView)list, p), nameof(ThreadList))
            .Ref(p.ListRef)
            .OnUnmount(list => source.Detach((ListView)list))
            .AutomationId("NotificationListView")
            .AutomationName("GitHub notifications");
    }

    private static Element Header(ThreadGroup group)
    {
        var count = group.Threads.Count;
        var quantity = count == 0 ? "" : group.IsLoading ? $"{count:N0}+" : $"{count:N0}";
        var description = count == 0 ? group.Label :
            $"{group.Label}, {(group.IsLoading ? "at least " : "")}{InboxSelectors.CountLabel(count)}";
        return HStack(8, Body(group.Label).SemiBold(), InboxTheme.SecondaryBody(quantity))
            .Padding(4, 6)
            .HeadingLevel(AutomationHeadingLevel.Level2)
            .AutomationName(description)
            .AutomationId($"Group_{group.Group}");
    }

    // Reactor's ListView<T> owns its ItemsSource and resets it on large
    // inserts. WinUI needs one persistent observable source for range
    // notifications and incremental inserts without losing the scroll anchor.
    private sealed class ThreadItems : ObservableCollection<string>, IItemsRangeInfo
    {
        private ThreadListProps _view = null!;
        private Dictionary<string, InboxRow> _rows = [];
        private readonly HashSet<ReactorHostControl> _realized = [];
        private readonly CancellationTokenSource _lifetime = new();
        private ItemIndexRange? _visible;
        private bool _updating;
        private bool _loading;
        private string? _requestedThrough;
        private readonly Button _more = new()
        {
            Content = "Load earlier notifications", Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        private event Action? Changed;

        public ListView CreateList()
        {
            var list = new ListView { ItemsSource = this, Padding = new Thickness(4, 4, 4, 8) };
            list.Resources["ListViewItemDisabledThemeOpacity"] = 1d;
            _more.Click += LoadEarlier;
            list.ChoosingItemContainer += PrepareRow;
            list.ContainerContentChanging += RecycleRow;
            list.SelectionChanged += Select;
            list.ItemClick += Open;
            return list;
        }

        public void Detach(ListView list)
        {
            _more.Click -= LoadEarlier;
            list.SelectionChanged -= Select;
            list.ItemClick -= Open;
            list.ChoosingItemContainer -= PrepareRow;
            list.ItemsSource = null;
            list.ContainerContentChanging -= RecycleRow;
            Dispose();
        }

        private void LoadEarlier(object sender, RoutedEventArgs args) => _view.Actions.LoadEarlier();

        private void Select(object sender, SelectionChangedEventArgs args)
        {
            if (!_updating && ((ListView)sender).SelectedItem is string id && id != _view.SelectedThreadId &&
                _rows.GetValueOrDefault(id)?.Thread != null)
                _view.Actions.SelectThread(id);
        }

        private void Open(object sender, ItemClickEventArgs args)
        {
            if (_view.IsNarrowLayout && args.ClickedItem is string id && _rows.GetValueOrDefault(id)?.Thread != null)
                _view.Actions.SelectThread(id);
        }

        public void Update(ListView list, ThreadListProps view)
        {
            var changed = _view?.List != view.List;
            var notify = changed || _view?.Now != view.Now;
            var checkRange = changed || _view?.HasEarlier != view.HasEarlier || _view.IsRefreshing != view.IsRefreshing;
            _view = view;
            _updating = true;
            try
            {
                list.SelectionMode = view.IsNarrowLayout ? ListViewSelectionMode.None : ListViewSelectionMode.Single;
                list.IsItemClickEnabled = view.IsNarrowLayout;
                list.Footer = view.HasEarlier ? _more : null;
                _more.IsEnabled = !view.IsRefreshing;
                if (changed)
                {
                    _rows = view.List.Rows.ToDictionary(row => row.Key);
                    InboxSelectors.UpdateKeys(this, view.List.Rows, _rows);
                }
                var selected = view.IsNarrowLayout ? null : view.SelectedThreadId;
                if (list.SelectedItem as string != selected) list.SelectedItem = selected;
            }
            finally { _updating = false; }
            if (notify) Changed?.Invoke();
            if (checkRange) _ = LoadVisibleRowsAsync();
        }

        private Action Subscribe(Action changed)
        {
            Changed += changed;
            return () => Changed -= changed;
        }

        private void RecycleRow(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args.InRecycleQueue && args.ItemContainer.Content is ReactorHostControl previous)
            {
                if (_realized.Remove(previous)) previous.Dispose();
                args.ItemContainer.Content = null;
                args.ItemContainer.ContextFlyout = null;
                AutomationProperties.SetLabeledBy(args.ItemContainer, null);
            }
            args.Handled = true;
        }

        private void PrepareRow(ListViewBase sender, ChoosingItemContainerEventArgs args)
        {
            var item = args.ItemContainer as ListViewItem ?? new ListViewItem();
            var key = (string)args.Item;
            var selectable = _rows[key].Thread != null;
            item.Padding = selectable ? new Thickness(0) : new Thickness(12, 0, 8, 0);
            item.IsEnabled = item.IsTabStop = selectable;
            item.ContextFlyout = selectable
                ? ThreadActions.Menu(() => _rows.GetValueOrDefault(key)?.Thread, _view.Actions)
                : null;
            var host = new ReactorHostControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            _realized.Add(host);
            host.Mount(ctx =>
            {
                var (row, now) = ctx.UseExternalStore(Subscribe, () => (_rows.GetValueOrDefault(key), _view.Now));
                if (row == null) return Empty();
                var content = row.Thread is { } thread
                    ? ThreadRow.Build(thread, now, _view.Actions)
                    : Header(row.Header!);
                return content.OnMountAdd(label => AutomationProperties.SetLabeledBy(item, label));
            });
            item.Content = host;
            args.ItemContainer = item;
            args.IsContainerPrepared = true;
        }

        public void RangesChanged(ItemIndexRange visibleRange, IReadOnlyList<ItemIndexRange> trackedItems)
        {
            _visible = visibleRange;
            if (!_updating) _ = LoadVisibleRowsAsync();
        }

        private async Task LoadVisibleRowsAsync()
        {
            if (_visible is not { Length: > 0 } range || _lifetime.IsCancellationRequested) return;
            // A short or heavily filtered list may never fill the viewport.
            // Only scroll-driven demand may automatically advance a page.
            // The native footer also works with the keyboard and short lists.
            if (_view.HasEarlier && !_view.IsRefreshing &&
                _view.List.PageAnchor(range.FirstIndex, range.LastIndex) is { } anchor && _requestedThrough != anchor)
            {
                _requestedThrough = anchor;
                _view.Actions.LoadEarlier();
            }
            if (_loading) return;
            _loading = true;
            try
            {
                // Coalesce scrolls during a lookup. Always use the latest range
                // and list, since a poll can change the rows at those indexes.
                while (_visible is { Length: > 0 } current)
                {
                    var list = _view.List;
                    var nearby = list.Nearby(current.FirstIndex, current.LastIndex);
                    if (nearby.Count == 0) break;
                    await _view.Actions.LoadDetails(nearby, _lifetime.Token);
                    if (_visible == current && _view.List == list) break;
                }
            }
            finally { _loading = false; }
        }

        // Closing a view may release the source without recycling every row.
        public void Dispose()
        {
            if (_lifetime.IsCancellationRequested) return;
            _visible = null;
            _lifetime.Cancel();
            _lifetime.Dispose();
            foreach (var host in _realized) host.Dispose();
            _realized.Clear();
        }
    }
}
