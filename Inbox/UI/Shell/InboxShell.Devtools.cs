using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Windows.UI.ViewManagement;

namespace Inbox.UI.Shell;

internal sealed partial class InboxShell
{
    private (WindowTitleBarTheme Theme, Action<FrameworkElement> WireRoot) UseDevtoolsThemeSync(
        Ref<ReactorWindow?> currentWindowRef)
    {
#if DEBUG
        var (observedExternalTheme, setObservedExternalTheme) = UseState<ElementTheme?>(null);
        var observedRef = UseRef<ElementTheme?>(null);
        observedRef.Current = observedExternalTheme;

        // Reset any Debug DevTools theme pin back to Default when Windows OS colors actually change.
        UseEffect(() =>
        {
            var uiSettings = new UISettings();
            void OnColorValuesChanged(UISettings _, object __)
            {
                if (observedRef.Current is null) return;
                var dq = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                void Reset()
                {
                    if ((currentWindowRef.Current ?? ReactorApp.PrimaryWindow)?.NativeWindow.Content is FrameworkElement wc)
                    {
                        wc.RequestedTheme = ElementTheme.Default;
                    }
                    setObservedExternalTheme(null);
                }
                if (dq is not null && !dq.HasThreadAccess) dq.TryEnqueue(Reset);
                else Reset();
            }
            uiSettings.ColorValuesChanged += OnColorValuesChanged;
            return () => uiSettings.ColorValuesChanged -= OnColorValuesChanged;
        }, Array.Empty<object>());

        var titleBarTheme = observedExternalTheme switch
        {
            ElementTheme.Dark => WindowTitleBarTheme.Dark,
            ElementTheme.Light => WindowTitleBarTheme.Light,
            _ => WindowTitleBarTheme.UseDefaultAppMode,
        };

        void WireRoot(FrameworkElement fe)
        {
            fe.ActualThemeChanged += (sender, _) =>
            {
                var actual = sender.ActualTheme;
                if (actual != ElementTheme.Light && actual != ElementTheme.Dark) return;
                var win = currentWindowRef.Current ?? ReactorApp.PrimaryWindow;
                if (win?.NativeWindow.Content is FrameworkElement wc && wc.ActualTheme != actual)
                {
                    wc.RequestedTheme = actual;
                    setObservedExternalTheme(actual);
                }
                else if (observedRef.Current is not null)
                {
                    setObservedExternalTheme(actual);
                }
            };
        }

        return (titleBarTheme, WireRoot);
#else
        return (WindowTitleBarTheme.UseDefaultAppMode, _ => { });
#endif
    }
}
