using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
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
    WindowTitleBarTheme PreferredTheme,
    ElementRef<AutoSuggestBox> SearchBoxRef);

internal sealed class InboxTitleBar : Component<InboxTitleBarProps>
{
    public override Element Render()
    {
        var p = Props;
        var searchBox = BuildSearchBox(p);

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

        var titleBar = (TitleBar("GitHub Inbox") with
        {
            AutoRefreshDragRegions = true,
            IsBackButtonVisible = p.ShowBackButton,
            IsBackButtonEnabled = p.ShowBackButton,
            OnBackRequested = p.OnBackRequested,
            Content = titleBarSearchContent,
            RightHeader = narrowSearchButton.VAlign(VerticalAlignment.Center),
        })
            .Tall()
            .PreferredTheme(p.PreferredTheme);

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
                PlaceholderText = "Search issues and pull requests",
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
            .AutomationName("Search by title, repository, @author, or number")
            .ToolTip("Search by title, repository, @author, or #number");
}
