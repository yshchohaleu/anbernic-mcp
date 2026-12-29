using System.Text.Json;
using System.Text.Json.Serialization;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Device;

/// <summary>What device_status answers. What only Wi-Fi knows is null when it did not answer.</summary>
public sealed record DeviceOverview(
    string? Model, string? Version, string? Build, int? BatteryPercent, bool? Charging,
    string? Screen, string? RunningGame, string? RunningSystem, bool? Unlocked,
    IReadOnlyList<string> Cards,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, long>? FreeBytes,
    string SavesFolder, string SettingsSavesFolder, string BiosFolder,
    JsonElement? Storage, JsonElement? Runtime, IReadOnlyList<string> Warnings);

public sealed class DeviceOverviews(
    DashboardClient client, DeviceState state, CardLayout layout, ICardReaders readers, WifiCheck wifi)
{
    public async Task<DeviceOverview> ReadAsync(CancellationToken ct)
    {
        await using var reader = await readers.OpenAsync(ct);

        (AuthState Auth, DeviceStatus Status, JsonElement Detail)? fetched = null;
        async Task<string?> FetchAsync(CancellationToken token)
        {
            fetched = (await client.GetAuthAsync(token), await state.ReadAsync(token),
                await state.ReadDetailAsync(token));
            return null;
        }

        // Over the cable the rest is extra. Without it, no answer is the failure it always was.
        if (reader.OverUsb) await wifi.AskAsync(FetchAsync, ct);
        else await FetchAsync(ct);

        var cards = await layout.GetCardsAsync(reader, ct);
        var saves = await layout.LocateAsync(reader, "save", ct);
        var pickles = await layout.LocateAsync(reader, "pickles", ct);
        var bios = await layout.LocateAsync(reader, "bios", ct);

        var (auth, status, detail) = (fetched?.Auth, fetched?.Status, fetched?.Detail);
        var warnings = new List<string>();
        Dictionary<string, long>? free = null;
        if (fetched is null)
        {
            warnings.Add("Wi-Fi did not answer: battery, versions and what is running are not known.");
            free = [];
            foreach (var card in cards)
                if (await reader.BrowseAsync(DevicePath.Of(card), ct) is { } top)
                    free[card] = top.FreeBytes;
        }

        if (auth is { Required: false })
            warnings.Add("Authentication is turned off in the Web Dashboard: anyone on this network can change " +
                         "the handheld, and it refuses screenshots.");
        if (auth is { ReadOnly: true })
            warnings.Add("The Web Dashboard is read-only: nothing on the handheld can be changed.");

        return new DeviceOverview(
            status?.Model, status?.Version, status?.Build, status?.BatteryPercent, status?.Charging,
            status?.Process, status?.Content?.Name, status?.Content?.System, auth?.Unlocked,
            cards, free, saves.ToString(), pickles.ToString(), bios.ToString(),
            status?.Storage,
            detail is { } read && read.TryGetProperty("runtime", out var runtime) ? runtime : null,
            warnings);
    }
}
