using System.Text;
using System.Text.Json;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Games;

/// <summary>Reads the handheld's own lists of systems and ROM folders.</summary>
public sealed class Catalogues(DashboardClient client, CardLayout layout)
{
    public async Task<CoreCatalogue> CoresAsync(CancellationToken ct) =>
        Read("core.json", await client.GetStringAsync("api/tools/core/core.json", ct), CoreCatalogue.Parse);

    public async Task<AssignMap> AssignAsync(ICardReader reader, CancellationToken ct)
    {
        var folder = await layout.LocateAsync(reader, "info/manifest", ct);
        var file = folder.Combine("assign.json");
        if (await reader.FindAsync(file, ct) is null) return AssignMap.From(await CoresAsync(ct));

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
