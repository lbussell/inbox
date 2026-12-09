using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shell;

internal sealed record InboxTitleBarProps(
    string SearchQuery,
    Action<string> OnSearchQueryChanged,
    bool IsWideLayout,
    double SearchWidth,
    bool NarrowSearchOpen,
    Action OnToggleNarrowSearch,
    bool ShowBackButton,
    Action OnBackRequested,
    bool IsCompactDensity,
    Action<bool> OnCompactDensityChanged,
    WindowTitleBarTheme PreferredTheme,
    ElementRef<AutoSuggestBox> SearchBoxRef);

internal sealed class InboxTitleBar : Component<InboxTitleBarProps>
{
    public override Element Render()
    {
        var p = Props;
        var currentWindow = UseWindow();

        void AlignRightInset(Microsoft.UI.Xaml.Controls.TitleBar tb)
        {
            if (VisualTreeHelper.GetChildrenCount(tb) == 0 ||
                VisualTreeHelper.GetChild(tb, 0) is not Grid layoutRoot)
            {
                return;
            }

            // WinUI TitleBar's UpdatePadding writes unscaled physical RightInset into RightPaddingColumn
            // at >100% DPI (tracked upstream in WinUI TitleBarTests). Look up by template part name and
            // scale by RasterizationScale, and keep the adjacent min-drag column compact (8 DIP).
            if (layoutRoot.FindName("RightPaddingColumn") is ColumnDefinition rightPadCol)
            {
                var rightPadIdx = layoutRoot.ColumnDefinitions.IndexOf(rightPadCol);
                if (rightPadIdx > 0)
                {
                    var minDragCol = layoutRoot.ColumnDefinitions[rightPadIdx - 1];
                    if (!minDragCol.Width.IsAbsolute || Math.Abs(minDragCol.Width.Value - 8.0) > 0.5)
                    {
                        minDragCol.Width = new GridLength(8.0);
                    }
                }

                var win = currentWindow ?? ReactorApp.PrimaryWindow;
                var rightInsetPx = win?.AppWindow?.TitleBar?.RightInset ?? 0;
                var scale = tb.XamlRoot?.RasterizationScale ?? 1.0;
                if (rightInsetPx > 0 && scale > 0)
                {
                    var captionDip = rightInsetPx / scale;
                    if (!rightPadCol.Width.IsAbsolute || Math.Abs(rightPadCol.Width.Value - captionDip) > 0.5)
                    {
                        rightPadCol.Width = new GridLength(captionDip);
                    }
                }
            }
        }

        var searchBox = BuildSearchBox(p);

        var settingsMenu = MenuItems(
            ToggleMenuItem("Compact list density", p.IsCompactDensity, p.OnCompactDensityChanged));

        var settingsButton = Button(
                Icon(FontIcon(Glyphs.Settings, fontSize: 16)),
                onClick: null)
            .SubtleButton()
            .MinWidth(40)
            .MinHeight(32)
            .Padding(8, 5)
            .AccessKey("S")
            .WithFlyout(settingsMenu)
            .WithKey("hdr-settings")
            .AutomationId("BtnSettings")
            .AutomationName("Settings")
            .ToolTip("Settings");

        var narrowSearchButton = Button(
                Icon(FontIcon(Glyphs.Search, fontSize: 16)),
                p.OnToggleNarrowSearch)
            .SubtleButton()
            .MinWidth(40)
            .MinHeight(32)
            .Padding(8, 5)
            .IsVisible(!p.IsWideLayout)
            .WithKey("hdr-search")
            .AutomationId("BtnToggleNarrowSearch")
            .AutomationName("Search")
            .ToolTip("Search notifications (Ctrl+F)");

        Element titleBarSearchContent = p.IsWideLayout
            ? searchBox.Width(p.SearchWidth).HAlign(HorizontalAlignment.Center)
            : Empty();

        var titleBar = (TitleBar("Unified Inbox") with
        {
            AutoRefreshDragRegions = true,
            IsBackButtonVisible = p.ShowBackButton,
            IsBackButtonEnabled = p.ShowBackButton,
            OnBackRequested = p.OnBackRequested,
            Content = titleBarSearchContent,
            RightHeader = HStack(4, narrowSearchButton, settingsButton)
                .VAlign(VerticalAlignment.Center),
        })
            .Tall()
            .PreferredTheme(p.PreferredTheme)
            .OnMount(el =>
            {
                if (el is Microsoft.UI.Xaml.Controls.TitleBar tb)
                {
                    AlignRightInset(tb);
                }
            })
            .OnSizeChanged((sender, _) =>
            {
                if (sender is Microsoft.UI.Xaml.Controls.TitleBar tb)
                {
                    AlignRightInset(tb);
                }
            });

        Element narrowSearchStrip = !p.IsWideLayout && p.NarrowSearchOpen
            ? Border(searchBox.HAlign(HorizontalAlignment.Stretch))
                .Padding(16, 4, 16, 8)
            : Empty();

        return VStack(0, titleBar, narrowSearchStrip);
    }

    private static Element BuildSearchBox(InboxTitleBarProps p) =>
        (AutoSuggestBox(
                text: p.SearchQuery,
                onTextChanged: p.OnSearchQueryChanged,
                onQuerySubmitted: p.OnSearchQueryChanged) with
            {
                PlaceholderText = "Search notifications\u2026",
                QueryIcon = SymbolIcon("Find"),
            })
            .VAlign(VerticalAlignment.Center)
            .Landmark(AutomationLandmarkType.Search)
            .Ref(p.SearchBoxRef)
            .OnMount(el => AutomationProperties.SetAcceleratorKey(el, "Ctrl+F"))
            .OnPreviewKeyDown((_, e) =>
            {
                if (e.Key == VirtualKey.Escape)
                {
                    if (!string.IsNullOrEmpty(p.SearchQuery))
                    {
                        p.OnSearchQueryChanged("");
                        e.Handled = true;
                    }
                    else if (!p.IsWideLayout && p.NarrowSearchOpen)
                    {
                        p.OnToggleNarrowSearch();
                        e.Handled = true;
                    }
                }
            })
            .AutomationId("SearchAutoSuggestBox")
            .AutomationName("Search notifications");
}
