using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Inbox.UI.Shared;

internal static class WheelScrolling
{
    private const uint GetWheelScrollLines = 0x0068;
    private static readonly ScrollingScrollOptions Immediate = new(ScrollingAnimationMode.Disabled);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", ExactSpelling = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out uint value, uint flags);

    public static void Enable(FrameworkElement list)
    {
        list.Loaded -= OnLoaded;
        list.Loaded += OnLoaded;
        if (list.IsLoaded) OnLoaded(list, null);
    }

    // Handle the wheel on the content before it bubbles to the native
    // scroller. This also leaves nested controls first refusal on input.
    private static void OnLoaded(object sender, RoutedEventArgs? args)
    {
        var content = sender switch
        {
            ListView list => list.ItemsPanelRoot,
            ItemsView timeline => timeline.ScrollView?.Content as UIElement,
            _ => null,
        };
        if (content == null) return;
        // ScrollView otherwise consumes the wheel in the compositor before
        // XAML can route it. Keep touch and precision touchpad input native.
        if (sender is ItemsView items)
            items.ScrollView.IgnoredInputKinds |= ScrollingInputKinds.MouseWheel;
        content.PointerWheelChanged -= OnWheel;
        content.PointerWheelChanged += OnWheel;
    }

    private static void OnWheel(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
            args.KeyModifiers != VirtualKeyModifiers.None) return;
        var point = args.GetCurrentPoint(null).Properties;
        if (point.IsHorizontalMouseWheel || point.MouseWheelDelta == 0) return;

        for (var parent = VisualTreeHelper.GetParent((UIElement)sender); parent != null;
             parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not (ScrollView or ScrollViewer)) continue;
            args.Handled = Scroll(parent, point.MouseWheelDelta);
            return;
        }
    }

    private static bool Scroll(DependencyObject scroller, int delta)
    {
        if (!SystemParametersInfo(GetWheelScrollLines, 0, out var lines, 0)) return false;
        var viewport = scroller is ScrollView view ? view.ViewportHeight : ((ScrollViewer)scroller).ViewportHeight;
        var distance = WheelDistance.Calculate(delta, lines, viewport);
        if (distance == 0) return true;
        if (scroller is ScrollViewer list)
        {
            var target = Math.Clamp(list.VerticalOffset + distance, 0, list.ScrollableHeight);
            if (target != list.VerticalOffset) list.ChangeView(null, target, null, disableAnimation: true);
        }
        else
        {
            ((ScrollView)scroller).ScrollBy(0, distance, Immediate);
        }
        return true;
    }
}
