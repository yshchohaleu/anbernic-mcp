using System.Text;
using System.Text.Json;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Games;

/// <summary>Reads the handheld's own lists of systems and ROM folders.</summary>
public sealed class Catalogues(DashboardClient client, CardLayout layout, WifiCheck wifi, BackupStore backups)
{
    /// <summary>
    /// The list of systems, which only the dashboard gives. Over the cable, the last one it gave is kept on the PC
    /// and serves when it does not answer.
    /// </summary>
    public async Task<CoreCatalogue> CoresAsync(bool overUsb, CancellationToken ct)
    {
        var kept = Path.Combine(backups.BackupDir, "cache", "core.json");
        if (!overUsb) return await FetchAsync(kept, ct);

        if (await wifi.AnswersAsync(ct))
        {
            try
            {
                return await FetchAsync(kept, ct);
            }
            catch (AnbernicException) when (File.Exists(kept))
            {
                // Wi-Fi went, or the answer was no good: the kept one still is.
            }
        }

        return File.Exists(kept)
            ? Read("core.json", await File.ReadAllTextAsync(kept, ct), CoreCatalogue.Parse)
            : throw new AnbernicException(ErrorKind.Unavailable,
                "The list of systems has not been fetched from the handheld yet. Turn on Wi-Fi once.");
    }

    private async Task<CoreCatalogue> FetchAsync(string kept, CancellationToken ct)
    {
        var json = await client.GetStringAsync("api/tools/core/core.json", ct);
        var cores = Read("core.json", json, CoreCatalogue.Parse);
        Keep(kept, json);
        return cores;
    }

    private static void Keep(string file, string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".partial", json);
            File.Move(file + ".partial", file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only Wi-Fi being off later would miss it.
        }
    }

    public async Task<AssignMap> AssignAsync(ICardReader reader, CancellationToken ct)
    {
        var folder = await layout.LocateAsync(reader, "info/manifest", ct);
        var file = folder.Combine("assign.json");
        if (await reader.FindAsync(file, ct) is null) return AssignMap.From(await CoresAsync(reader.OverUsb, ct));

        var content = new MemoryStream();
        await reader.DownloadAsync(file, content, ct);
        return Read("assign.json", Encoding.UTF8.GetString(content.ToArray()).TrimStart('\uFEFF'), AssignMap.Parse);
    }

    private static T Read<T>(string name, string json, Func<string, T> parse)
    {
        try
        {
            return parse(json);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new AnbernicException(ErrorKind.Refused, $"The handheld's {name} was not understood.", e);
        }
    }
}
