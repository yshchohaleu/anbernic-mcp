using AnbernicMcp.Device;

namespace AnbernicMcp.Changes;

/// <summary>A way for one change to go, and why it is not the cable when the handheld is on it.</summary>
public sealed record Route(IChangeWriter Writer, bool OverUsb, string? WhyNotUsb);

public interface IChangeRouter
{
    /// <summary>The way for a change that writes or removes these paths. The caller closes its writer.</summary>
    /// <param name="readOverUsb">Whether the change was planned from what the cable showed.</param>
    Task<Route> ChooseAsync(IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct);
}

/// <summary>Every change over the dashboard.</summary>
public sealed class DashboardRoute(DeviceWriter writer) : IChangeRouter
{
    public Task<Route> ChooseAsync(IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct) =>
        Task.FromResult(new Route(writer, OverUsb: false, WhyNotUsb: null));
}
