using AnbernicMcp.Dashboard;

namespace AnbernicMcp.Device;

/// <summary>Where MustardOS keeps things: a folder under MUOS on SD2 wins over the one on SD1.</summary>
public sealed class CardLayout(DashboardClient client)
{
    private const string Primary = "mmc";
    private const string Secondary = "sdcard";

    public async Task<IReadOnlyList<string>> GetCardsAsync(CancellationToken ct)
    {
        var roots = await client.GetRootsAsync(ct);
        return [.. new[] { Primary, Secondary }.Where(card => roots.Any(root => root.Id == card))];
    }

    public async Task<DevicePath> LocateAsync(string location, CancellationToken ct)
    {
        if ((await GetCardsAsync(ct)).Contains(Secondary))
        {
            var folder = DevicePath.Of(Secondary, $"MUOS/{location}");
            if (await client.BrowseAsync(folder, ct) is not null) return folder;
        }

        return DevicePath.Of(Primary, $"MUOS/{location}");
    }
}
