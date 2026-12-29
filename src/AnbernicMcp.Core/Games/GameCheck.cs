using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Games;

public sealed record SystemReport(string Name, string? DefaultCore, bool DefaultNeedsBios, IReadOnlyList<BiosResult> Bios);

public sealed record PortMatch(string Title, string Name, bool Installed, string? Runtime);

public sealed record GameReport(
    string? Model, string? Version, IReadOnlyDictionary<string, long> FreeBytes,
    SystemReport? System, string? SystemNote,
    string? PortSource, DateTimeOffset? PortListDate, IReadOnlyList<PortMatch> Ports, string? PortNote);

/// <summary>What is known about getting one game onto this handheld.</summary>
public sealed class GameCheck(
    ICardReaders readers, DeviceState state, WifiCheck wifi, CardLayout layout,
    Catalogues catalogues, BiosInspector bios, PortCatalogue portCatalogue)
{
    private const int MaxPorts = 20;

    public async Task<GameReport> CheckAsync(string title, string? system, CancellationToken ct)
    {
        var wanted = Simplify(title);
        if (wanted.Length == 0)
            throw new AnbernicException(ErrorKind.Invalid, "Give the title of the game.");

        var free = new Dictionary<string, long>();
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await readers.OpenAsync(ct);
        var status = await StatusAsync(reader.OverUsb, ct);
        foreach (var card in await layout.GetCardsAsync(reader, ct))
        {
            if (await reader.BrowseAsync(DevicePath.Of(card), ct) is { } top) free[card] = top.FreeBytes;
            if (await reader.BrowseAsync(DevicePath.Of(card, "ROMS/Ports"), ct) is { } scripts)
                installed.UnionWith(scripts.Items.Where(item => !item.IsDirectory).Select(item => item.Name));
        }

        SystemReport? report = null;
        string? systemNote = null;
        if (string.IsNullOrWhiteSpace(system))
            systemNote = "Give a system, for example 'PS1', to get BIOS status.";
        else
        {
            var cores = await catalogues.CoresAsync(reader.OverUsb, ct);
            if (cores.Find(system) is { } found)
                report = new SystemReport(found.Name, found.DefaultCore, found.DefaultNeedsBios,
                    await bios.CheckAsync(reader, found, ct));
            else
                systemNote = $"The handheld has no system called '{system}'. It knows: " +
                             string.Join(", ", cores.Systems.Select(known => known.Name)) + ".";
        }

        try
        {
            var list = await portCatalogue.GetAsync(reader, ct);
            var matches = list.Ports
                .Where(port => Simplify(port.Title).Contains(wanted, StringComparison.Ordinal))
                .OrderBy(port => port.Title, StringComparer.OrdinalIgnoreCase)
                .Take(MaxPorts)
                .Select(port => new PortMatch(port.Title, port.Name,
                    port.Items.Any(item => item.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) && installed.Contains(item)),
                    port.Runtime))
                .ToList();
            return new GameReport(status?.Model, status?.Version, free, report, systemNote,
                list.Source, list.AsOf, matches, null);
        }
        catch (AnbernicException e) when (e.Kind == ErrorKind.Unavailable)
        {
            // The rest of the answer is still worth having.
            return new GameReport(status?.Model, status?.Version, free, report, systemNote, null, null, [], e.Message);
        }
    }

    /// <summary>The handheld's status, or null when it was to be had only over Wi-Fi and Wi-Fi did not answer.</summary>
    private async Task<DeviceStatus?> StatusAsync(bool overUsb, CancellationToken ct)
    {
        if (!overUsb) return await state.ReadAsync(ct);

        DeviceStatus? status = null;
        await wifi.AskAsync(async token =>
        {
            status = await state.ReadAsync(token);
            return null;
        }, ct);
        return status;
    }

    /// <summary>Letters and digits only, so that punctuation in a title does not hide a match.</summary>
    private static string Simplify(string title) => string.Concat(title.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
