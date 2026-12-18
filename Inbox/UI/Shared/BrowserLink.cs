using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Core.V1Protocol;
using Microsoft.UI.Reactor.Core.V1Protocol.Descriptor;
using Microsoft.UI.Xaml.Controls;

namespace Inbox.UI.Shared;

// Reactor's HyperlinkButton factory accepts only a string. Describe WinUI's
// regular Content slot so that links can also contain an icon or an avatar.
internal sealed record BrowserLink(Element Child, Uri Target) : Element
{
    public static BrowserLink To(Element content, Uri target) =>
        new BrowserLink(content, target)
            .Foreground(Theme.PrimaryText)
            .CornerRadius(InboxTheme.ControlCornerRadius)
            .Resources(r => r
                .Set("HyperlinkButtonForegroundPointerOver", Theme.PrimaryText)
                .Set("HyperlinkButtonForegroundPressed", Theme.SecondaryText));

    public static void Register() =>
        ControlRegistry.Register<BrowserLink, HyperlinkButton>(static () =>
            new DescriptorHandler<BrowserLink, HyperlinkButton>(
                new ControlDescriptor<BrowserLink, HyperlinkButton>
                {
                    Children = new SingleContent<BrowserLink, HyperlinkButton>(
                        link => link.Child, (button, child) => button.Content = child)
                    {
                        GetCurrentChild = button => button.Content as Microsoft.UI.Xaml.UIElement,
                    },
                }.OneWay(link => link.Target, (button, uri) => button.NavigateUri = uri)));
}
