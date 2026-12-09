using Inbox.UI.Shared;
using Inbox.UI.Shell;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using static Microsoft.UI.Reactor.Factories;

// Dependency Injection container is built once in ServiceRegistration.DefaultServiceProvider.
// Swap MockNotificationService in ServiceRegistration.ConfigureServices when real providers are ready.
ReactorApp.Run<App>(
    new WindowSpec
    {
        Title = "Unified Inbox",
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
