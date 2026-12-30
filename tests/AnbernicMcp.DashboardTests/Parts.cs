using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;
using AnbernicMcp.Usb;

namespace AnbernicMcp.DashboardTests;

/// <summary>Parts of the server that most tests build the same way.</summary>
internal static class Parts
{
    public static WifiCheck Wifi(DashboardClient client) => new(client, TimeProvider.System);

    public static Menus Menus(DashboardClient client) =>
        new(new DeviceState(client, TimeProvider.System), Wifi(client));

    /// <param name="pc">The backup folder, where the list of systems is kept.</param>
    public static Catalogues Catalogues(DashboardClient client, CardLayout layout, string pc) =>
        new(client, layout, Wifi(client), new BackupStore(pc, TimeProvider.System));
}

/// <summary>Reading over the dashboard only.</summary>
internal sealed class DashboardReaders(DashboardClient client) : ICardReaders
{
    private readonly DashboardReader _reader = new(client);

    public Task<ICardReader> OpenAsync(CancellationToken ct) => Task.FromResult<ICardReader>(_reader);

    public Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct) => OpenAsync(ct);
}

/// <summary>Every change over the dashboard.</summary>
internal sealed class DashboardRoute(DeviceWriter writer) : IChangeRouter
{
    public Task<Route> ChooseAsync(IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct) =>
        Task.FromResult(new Route(writer, OverUsb: false, WhyNotUsb: null));
}

/// <summary>Reading over the cable, with a dashboard behind it for what is not on the cards.</summary>
internal sealed class ThroughCable(ContainerUsb usb, DashboardClient others) : ICardReaders
{
    public Task<ICardReader> OpenAsync(CancellationToken ct) =>
        Task.FromResult<ICardReader>(new UsbReader(usb.OpenAsync, new DashboardReader(others)));

    public Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct) => OpenAsync(ct);
}

/// <summary>Every change over the cable.</summary>
internal sealed class CableRoute(ContainerUsb usb, DashboardClient client, BackupStore store) : IChangeRouter
{
    public async Task<Route> ChooseAsync(
        IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct) =>
        new(new UsbWriter((await usb.OpenAsync(ct))!, Parts.Wifi(client), client, store),
            OverUsb: true, WhyNotUsb: null);
}
