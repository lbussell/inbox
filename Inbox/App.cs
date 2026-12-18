using Inbox.UI.Shared;
using Inbox.UI.Shell;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;

BrowserLink.Register();
ReactorApp.Run<App>(
    new WindowSpec
    {
        Title = "GitHub Inbox",
        Width = 1280,
        Height = 820,
        MinWidth = 680,
        MinHeight = 540,
        Backdrop = BackdropChoice.Of(BackdropKind.Mica),
    },
    configure: _ => InboxTheme.Register());

sealed class App : Component
{
    public override Element Render() => Component<InboxShell>();
}
