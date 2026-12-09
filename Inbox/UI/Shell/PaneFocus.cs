using Microsoft.UI.Reactor;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Inbox.UI.Shell;

/// <summary>
/// Shared focus helpers for F6 pane cycling, low-priority post-mount focus, and text-input checks.
/// </summary>
internal static class PaneFocus
{
    public static void Enqueue(Func<Control?> getTarget)
    {
        var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        dq?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            getTarget()?.Focus(FocusState.Programmatic);
        });
    }

    public static object? GetFocusedElement(ReactorWindow? currentWindow)
    {
        var xamlRoot = (currentWindow ?? ReactorApp.PrimaryWindow)?.NativeWindow.Content?.XamlRoot;
        return xamlRoot is not null
            ? Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(xamlRoot)
            : null;
    }

    public static bool IsTextInputFocused(ReactorWindow? currentWindow) =>
        GetFocusedElement(currentWindow) is TextBox or AutoSuggestBox;

    public static void Cycle(
        ReactorWindow? currentWindow,
        IReadOnlyList<Control> targets,
        bool reverse)
    {
        if (targets.Count == 0) return;

        var focused = GetFocusedElement(currentWindow) as DependencyObject;
        var currentIdx = -1;
        if (focused is not null)
        {
            for (var i = 0; i < targets.Count; i++)
            {
                if (IsDescendantOrSelf(focused, targets[i]))
                {
                    currentIdx = i;
                    break;
                }
            }
        }

        var nextIdx = currentIdx < 0
            ? 0
            : (currentIdx + (reverse ? -1 : 1) + targets.Count) % targets.Count;
        targets[nextIdx].Focus(FocusState.Programmatic);
    }

    private static bool IsDescendantOrSelf(DependencyObject candidate, DependencyObject ancestor)
    {
        for (var current = candidate; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }
        return false;
    }
}
