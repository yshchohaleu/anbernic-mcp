using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;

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
