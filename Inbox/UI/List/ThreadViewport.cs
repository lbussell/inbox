using System.Collections.ObjectModel;
using Inbox.Models;
using Inbox.State;
using Inbox.UI.Shared;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Inbox.UI.List;

// A big date group can exceed Reactor's bulk-replace threshold. A collection
// Reset loses WinUI's scroll anchor and focus. Keep one native ListView and
// edit only the keys that changed, with Reactor views for realized rows only.
internal sealed class ThreadViewport : IDisposable
{
    private readonly ObservableCollection<string> _keys = [];
    private readonly Dictionary<ListViewItem, Cell> _cells = [];
    private readonly Reconciler _renderer = new();
    private const double BottomPadding = 8;
    private Dictionary<string, InboxRow> _rows = [];
    private ThreadListProps _current = null!;
    private ListView _list = null!;
    private DispatcherQueueTimer _timer = null!;
    private bool _updating;
    private bool _loading;
    private bool _recheck;
    private bool _disposed;
    private (int First, int Last) _range = (-1, -1);

    private double EndSpace
    {
        get => _list.Padding.Bottom - BottomPadding;
        set => _list.Padding = new Thickness(4, 4, 4, BottomPadding + value);
    }

    public ListView Create()
    {
        _list = new ListView
        {
            ItemsSource = _keys, ItemContainerTransitions = [],
            Padding = new Thickness(4, 4, 4, BottomPadding),
        };
        WheelScrolling.Enable(_list);
        _list.ChoosingItemContainer += Prepare;
        _list.ContainerContentChanging += Recycle;
        _list.SelectionChanged += OnSelected;
        _list.ItemClick += OnClick;
        _list.LayoutUpdated += OnLayout;
        _timer = _list.DispatcherQueue.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(90);
        _timer.IsRepeating = false;
        _timer.Tick += OnSettled;
        return _list;
    }

    public void Update(ThreadListProps next)
    {
        var changed = _current?.List != next.List;
        var tick = _current?.Now != next.Now || _current?.TextScale != next.TextScale;
        var searchChanged = _current != null && _current.Filters != next.Filters;
        if (searchChanged) EndSpace = 0;
        else if (_current != null && _current.List.Collapsed != next.List.Collapsed)
            PreserveHeader(_current.List.Collapsed, next.List);
        _current = next;
        _updating = true;
        try
        {
            _list.SelectionMode = next.IsNarrowLayout ? ListViewSelectionMode.None : ListViewSelectionMode.Single;
            _list.IsItemClickEnabled = next.IsNarrowLayout;
            if (changed)
            {
                _rows = next.List.Rows.ToDictionary(row => row.Key);
                InboxSelectors.UpdateKeys(_keys, next.List.Rows, _rows);
                _range = (-1, -1);
            }
            if (changed || tick)
            {
                foreach (var cell in _cells.Values) cell.Update(force: tick);
            }

            var selection = next.IsNarrowLayout ? null : next.SelectedThreadId;
            if (_list.SelectedItem as string != selection)
                _list.SelectedItem = selection != null && _rows.ContainsKey(selection) ? selection : null;
            if (searchChanged && _keys.Count > 0)
                _list.ScrollIntoView(_keys[0], ScrollIntoViewAlignment.Leading);
        }
        finally { _updating = false; }
        if (changed) OnLayout(null, null);
    }

    // Without enough rows after the toggled header, WinUI clamps the offset
    // to the new end of the list. A ListView footer can still be virtualized
    // on the first collapse. The presenter's padding is always measured.
    private void PreserveHeader(DateGroup before, InboxList next)
    {
        if (_list.ItemsPanelRoot is ItemsStackPanel { FirstVisibleIndex: 0 } &&
            _list.ContainerFromIndex(0) is ListViewItem top &&
            top.TransformToVisual(_list).TransformPoint(new()).Y >= _list.Padding.Top)
        {
            EndSpace = 0;
            return;
        }
        var toggled = next.Collapsed ^ before;
        var index = _keys.IndexOf($"group-{toggled}");
        if (index < 0 || _list.ContainerFromIndex(index) is not ListViewItem header) return;
        var y = header.TransformToVisual(_list).TransformPoint(new()).Y;
        if (y + header.ActualHeight <= 0 || y >= _list.ActualHeight) return;
        var gap = _list.ActualHeight - BottomPadding - y - header.ActualHeight;
        // Every following container is at least one header high. Once the
        // remaining content is measured we can trim any surplus at rest.
        var remaining = 0;
        for (var i = next.Rows.Count - 1; i >= 0 && next.Rows[i].Header?.Group != toggled; i--)
            remaining++;
        gap -= remaining * header.ActualHeight;
        EndSpace = Math.Max(0, Math.Ceiling(gap));
    }

    private void OnSelected(object sender, SelectionChangedEventArgs args)
    {
        if (!_updating && _list.SelectedItem is string key && key != _current.SelectedThreadId &&
            _rows.GetValueOrDefault(key)?.Thread is { } thread)
            _current.Actions.SelectThread(thread.Id);
    }

    private void OnClick(object sender, ItemClickEventArgs args)
    {
        if (_current.IsNarrowLayout && args.ClickedItem is string key && _rows.GetValueOrDefault(key)?.Thread is { } thread)
            _current.Actions.SelectThread(thread.Id);
    }

    private void Prepare(ListViewBase sender, ChoosingItemContainerEventArgs args)
    {
        if (args.Item is not string key) return;
        var container = args.ItemContainer as ListViewItem ?? new ListViewItem();
        if (_cells.Remove(container, out var old)) old.Clear();
        if (_rows.GetValueOrDefault(key)?.Header != null) container.ContextRequested += OnHeaderContextRequested;
        var cell = new Cell(this, container, key);
        _cells.Add(container, cell);
        cell.Update();
        args.ItemContainer = container;
        args.IsContainerPrepared = true;
    }

    private static void OnHeaderContextRequested(UIElement sender, ContextRequestedEventArgs args) =>
        args.Handled = true;

    private void Recycle(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue && args.ItemContainer is ListViewItem container &&
            _cells.Remove(container, out var old)) old.Clear();
        args.Handled = true;
    }

    private sealed class Cell(ThreadViewport owner, ListViewItem container, string key)
    {
        private Element? _element;
        private FrameworkElement? _root;
        private InboxRow? _data;
        private bool _collapsed;
        private DateTimeOffset _now;

        public void Update(bool force = false)
        {
            if (!owner._rows.TryGetValue(key, out var row)) return;
            var props = owner._current;
            var collapsed = row.Header is { } group && props.List.Collapsed.HasFlag(group.Group);
            if (!force && _data == row && _collapsed == collapsed && _now == props.Now) return;
            _data = row;
            _collapsed = collapsed;
            _now = props.Now;
            var next = row.Thread is { } thread
                ? ThreadRow.Build(thread, props.Now, props.TextScale, props.Actions)
                : ThreadList.Header(row.Header!, collapsed, props.Actions);
            var content = (FrameworkElement)owner._renderer.Reconcile(_element, next, _root, RenderRequested)!;
            _element = next;
            _root = content;
            if (!ReferenceEquals(container.Content, content)) container.Content = content;
            // Shift+F10 targets the container, not its template. Bind in the
            // same pass as content and always erase the previous item's menu.
            container.ContextFlyout = row.Thread == null ? null : content.ContextFlyout;
            AutomationProperties.SetName(container, AutomationProperties.GetName(content));
        }

        private void RenderRequested() => container.DispatcherQueue.TryEnqueue(() =>
        {
            if (_root != null) Update(force: true);
        });

        public void Clear()
        {
            if (_data?.Header != null) container.ContextRequested -= OnHeaderContextRequested;
            container.ContextFlyout = null;
            AutomationProperties.SetName(container, "");
            if (ReferenceEquals(container.Content, _root)) container.Content = null;
            if (_root != null) owner._renderer.UnmountChild(_root);
            _root = null;
        }
    }

    private void OnLayout(object? sender, object? args)
    {
        if (_updating || _list.ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex < 0) return;
        var next = (panel.FirstVisibleIndex, panel.LastVisibleIndex);
        if (next == _range) return;
        _range = next;
        _timer.Stop();
        _timer.Start();
    }

    private async void OnSettled(DispatcherQueueTimer timer, object args)
    {
        var (first, last) = _range;
        if (_disposed || first < 0 || last < first || !_list.IsLoaded) return;
        if (EndSpace > 0)
        {
            if (last < _keys.Count - 1) EndSpace = 0;
            else if (_list.ContainerFromIndex(last) is ListViewItem tail)
            {
                var bottom = tail.TransformToVisual(_list).TransformPoint(new()).Y + tail.ActualHeight;
                EndSpace = Math.Clamp(Math.Ceiling(_list.ActualHeight - BottomPadding - bottom), 0, EndSpace);
            }
        }
        // At most one viewport request is active. If several scroll stops
        // occur during it, re-read the current view instead of queuing them.
        if (_loading)
        {
            _recheck = true;
            return;
        }
        var rows = _current.List.Rows;
        var nearby = new List<NotificationThread>();
        for (var i = Math.Max(0, first - 2); i <= Math.Min(last + 3, rows.Count - 1); i++)
            if (rows[i].Thread is { NeedsDetails: true } thread) nearby.Add(thread);
        if (nearby.Count == 0) return;
        _loading = true;
        try { await _current.Actions.LoadDetails(nearby); }
        finally
        {
            _loading = false;
            if (_recheck && !_disposed) _timer.Start();
            _recheck = false;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnSettled;
        _list.LayoutUpdated -= OnLayout;
        _list.ChoosingItemContainer -= Prepare;
        _list.ContainerContentChanging -= Recycle;
        _list.SelectionChanged -= OnSelected;
        _list.ItemClick -= OnClick;
        foreach (var cell in _cells.Values) cell.Clear();
        _cells.Clear();
        _renderer.Dispose();
    }
}
