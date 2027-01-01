using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;
using AnbernicMcp.Removal;
using AnbernicMcp.Saves;
using AnbernicMcp.Screen;
using AnbernicMcp.Usb;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        .AddSingleton<WifiCheck>()
        .AddSingleton<Menus>()
        .AddSingleton<DeviceOverviews>()
        .AddSingleton<ScreenCapture>()
        .AddSingleton<FileReader>()
        .AddSingleton<FileCopier>()
        .AddUsb()
        .AddSingleton<Cable>()
        .AddSingleton<ICardReaders, CableReaders>()
        .AddSingleton<IChangeRouter, ChangeRouter>()
        .AddSingleton<PendingChanges>()
        .AddSingleton(services => new Copies(services.GetRequiredService<TimeProvider>(), settings.AnswerAfter))
        .AddSingleton(services => new BackupStore(settings.BackupDir, services.GetRequiredService<TimeProvider>()))
        .AddSingleton<DeviceWriter>()
        .AddSingleton<EditPlanner>()
        .AddSingleton<FolderPlanner>()
        .AddSingleton<Catalogues>()
        .AddSingleton<BiosInspector>()
        .AddSingleton(_ => new PortCatalogue())
        .AddSingleton<GameCheck>()
        .AddSingleton<InstallPlanner>()
        .AddSingleton<SaveBackups>()
        .AddSingleton<RemovalPlanner>();

    // There is no USB unless one was registered before this.
    private static IServiceCollection AddUsb(this IServiceCollection services)
    {
        services.TryAddSingleton<IUsbHandheld, NoUsb>();
        return services;
    }
}
