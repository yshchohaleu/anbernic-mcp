using System.Text.Json;
using AnbernicMcp.Dashboard;

namespace AnbernicMcp.Device;

public sealed record RunningContent(string Name, string System, string Core);

public sealed record DeviceStatus(
    long Epoch, string Version, string Build, int? BatteryPercent, bool Charging,
    string Process, string? Module, RunningContent? Content, JsonElement Storage, string? Model);

internal sealed record StatusReply(long Epoch, DeviceReply Device, BatteryReply? Battery, RunningReply Running, JsonElement Storage);

internal sealed record DeviceReply(string Version, string Build, string? Name);

internal sealed record BatteryReply(int? Capacity, bool Charging);

internal sealed record RunningReply(string Process, string? Module, RunningContent? Content);

/// <summary>What the handheld is doing, from the status files its dashboard keeps up to date.</summary>
public sealed class DeviceState(DashboardClient client, TimeProvider time)
{
    private const string Menu = "muxfrontend";
    private static readonly TimeSpan FreshWithin = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(1);

    public async Task<DeviceStatus> ReadAsync(CancellationToken ct)
    {
        var reply = await client.GetJsonAsync<StatusReply>("state/status.json", ct);
        return new DeviceStatus(
            reply.Epoch, reply.Device.Version, reply.Device.Build,
            reply.Battery?.Capacity, reply.Battery?.Charging ?? false,
            reply.Running.Process, reply.Running.Module, reply.Running.Content, reply.Storage, reply.Device.Name);
    }

    public Task<JsonElement> ReadDetailAsync(CancellationToken ct) =>
        client.GetJsonAsync<JsonElement>("state/detail.json", ct);

    /// <summary>
    /// Returns the status only when it is newly written and shows the menus, so that nothing is changed
    /// while a game is running.
    /// </summary>
    public async Task<DeviceStatus> EnsureInMenusAsync(CancellationToken ct)
    {
        var status = await FreshAsync(ct);
        if (WhyBusy(status) is { } why) throw new AnbernicException(ErrorKind.Refused, why);
        return status;
    }

    /// <summary>Why nothing may be changed just now, or null when the menus are showing.</summary>
    public async Task<string?> WhyNotInMenusAsync(CancellationToken ct) => WhyBusy(await FreshAsync(ct));

    private static string? WhyBusy(DeviceStatus status) =>
        status.Content is { } content ? $"'{content.Name}' is running on the handheld. Quit to the menu first." :
        status.Process != Menu
            ? $"The handheld is busy ({status.Process}). Go back to the main menu first."
            : null;

    private async Task<DeviceStatus> FreshAsync(CancellationToken ct)
    {
        var first = await ReadAsync(ct);
        var started = time.GetTimestamp();
        DeviceStatus status;
        do
        {
            if (time.GetElapsedTime(started) > FreshWithin)
                throw new AnbernicException(ErrorKind.Unavailable,
                    "The handheld's status is not updating, so it cannot be checked that no game is running. " +
                    "Wake it, or restart the Web Dashboard, then try again.");

            await Task.Delay(PollEvery, time, ct);
            status = await ReadAsync(ct);
        }
        while (status.Epoch <= first.Epoch);
        return status;
    }
}
