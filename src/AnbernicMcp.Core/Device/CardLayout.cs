using AnbernicMcp.Reading;

namespace AnbernicMcp.Device;

/// <summary>Where MustardOS keeps things: a folder under MUOS on SD2 wins over the one on SD1.</summary>
public sealed class CardLayout
{
    private const string Primary = "mmc";
    private const string Secondary = "sdcard";

    public Task<IReadOnlyList<string>> GetCardsAsync(ICardReader reader, CancellationToken ct) => reader.CardsAsync(ct);

    public async Task<DevicePath> LocateAsync(ICardReader reader, string location, CancellationToken ct)
    {
        if ((await GetCardsAsync(reader, ct)).Contains(Secondary))
        {
            var folder = DevicePath.Of(Secondary, $"MUOS/{location}");
            if (await reader.BrowseAsync(folder, ct) is not null) return folder;
        }

        return DevicePath.Of(Primary, $"MUOS/{location}");
    }
}
