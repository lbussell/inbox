using Inbox.UI.Shared;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using static Microsoft.UI.Reactor.Factories;

namespace Inbox.UI.Shell;

/// <summary>
/// Responsive master-detail container that keeps both panes mounted across narrow drill-in/back
/// transitions so the list preserves its exact scroll and container state.
/// </summary>
internal static class MasterDetailLayout
{
    public static Element Build(
        Element listPane,
        Element detailPane,
        bool isWideLayout,
        bool showDetailInNarrow,
        double listWidth)
    {
        var listSurface = (isWideLayout
            ? Border(listPane)
            : Border(listPane)
                .Background(Theme.LayerFill)
                .BorderBrush(Theme.CardStroke)
                .BorderThickness(0, 1, 0, 0))
            .IsVisible(isWideLayout || !showDetailInNarrow)
            .Landmark(AutomationLandmarkType.Navigation)
            .AutomationName("Notifications list");

        var detailSurface = Border(detailPane)
            .Background(Theme.LayerFill)
            .BorderBrush(Theme.CardStroke)
            .BorderThickness(isWideLayout ? new Thickness(1, 1, 0, 0) : new Thickness(0, 1, 0, 0))
            .CornerRadius(isWideLayout
                ? new CornerRadius(InboxTheme.OverlayCornerRadius.TopLeft, 0, 0, 0)
                : new CornerRadius(0))
            .IsVisible(isWideLayout || showDetailInNarrow)
            .Landmark(AutomationLandmarkType.Main)
            .AutomationName("Notification details");

        if (isWideLayout)
        {
            return Grid(
                columns: [GridSize.Px(listWidth), GridSize.Star(1)],
                rows: [GridSize.Star(1)],
                listSurface.Grid(0, 0),
                detailSurface.Grid(0, 1));
        }

        return Grid(
            columns: [GridSize.Star(1)],
            rows: [GridSize.Star(1)],
            listSurface.Grid(0, 0),
            detailSurface.Grid(0, 0));
    }
}
