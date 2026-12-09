using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Reactor.Core;

namespace Inbox.Services;

/// <summary>
/// Central DI container setup and Reactor context bridge.
/// </summary>
public static class ServiceRegistration
{
    private static readonly Lazy<IServiceProvider> s_defaultProvider = new(BuildDefaultServiceProvider);

    public static IServiceProvider DefaultServiceProvider => s_defaultProvider.Value;

    public static readonly Context<IServiceProvider> ServicesContext =
        new(DefaultServiceProvider, nameof(ServicesContext));

    public static IServiceProvider BuildDefaultServiceProvider()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    public static IServiceCollection ConfigureServices(IServiceCollection services)
    {
        // Replace MockNotificationService with the real unified provider aggregator when ready.
        services.AddSingleton<INotificationService, MockNotificationService>();
        services.AddSingleton<ISettingsStore, LocalSettingsStore>();
        return services;
    }
}
