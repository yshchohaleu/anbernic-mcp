using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Games;
using AnbernicMcp.Removal;
using AnbernicMcp.Saves;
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
        .AddSingleton<FileReader>()
        .AddSingleton(services => new PendingChanges(
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<DashboardClient>().EnsureUnlockedAsync))
        .AddSingleton(services => new BackupStore(
            settings.BackupDir,
            services.GetRequiredService<DashboardClient>(),
            services.GetRequiredService<TimeProvider>()))
        .AddSingleton<DeviceWriter>()
        .AddSingleton<EditPlanner>()
        .AddSingleton<Catalogues>()
        .AddSingleton<BiosInspector>()
        .AddSingleton(services => new PortCatalogue(services.GetRequiredService<DashboardClient>()))
        .AddSingleton<GameCheck>()
        .AddSingleton<InstallPlanner>()
        .AddSingleton<SaveBackups>()
        .AddSingleton<RemovalPlanner>();
}
