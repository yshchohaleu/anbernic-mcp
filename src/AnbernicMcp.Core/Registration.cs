using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Screen;
using Microsoft.Extensions.DependencyInjection;

namespace AnbernicMcp;

public static class Registration
{
    /// <summary>Everything the tools use. Singletons: the session token and pending changes live in them.</summary>
    public static IServiceCollection AddAnbernic(this IServiceCollection services, Settings settings) => services
        .AddSingleton(settings)
        .AddSingleton(TimeProvider.System)
        .AddSingleton(_ => new DashboardClient(settings.Url))
        .AddSingleton<DeviceState>()
        .AddSingleton<CardLayout>()
        .AddSingleton<ScreenCapture>()
        .AddSingleton<FileReader>();
}
