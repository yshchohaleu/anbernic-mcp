using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Reading;

/// <summary>Reads over the Web Dashboard, which needs Wi-Fi and no code.</summary>
public sealed class DashboardReader(DashboardClient client) : ICardReader
{
    public bool OverUsb => false;

    public async Task<IReadOnlyList<string>> CardsAsync(CancellationToken ct)
    {
        var roots = await client.GetRootsAsync(ct);
        return [.. new[] { "mmc", "sdcard" }.Where(card => roots.Any(root => root.Id == card))];
    }

    public Task<Listing?> BrowseAsync(DevicePath folder, CancellationToken ct) => client.BrowseAsync(folder, ct);

    public Task DownloadAsync(
        DevicePath file, Stream destination, CancellationToken ct, IProgress<long>? received = null) =>
        client.DownloadAsync(file, destination, ct, received);

    public Task<byte[]> ReadStartAsync(DevicePath file, int maxBytes, CancellationToken ct) =>
        client.ReadStartAsync(file, maxBytes, ct);

    public Task<byte[]> ReadTailAsync(DevicePath file, int maxBytes, CancellationToken ct) =>
        client.ReadTailAsync(file, maxBytes, ct);

    // The client is shared and outlives any one call.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class DashboardReaders(DashboardClient client) : ICardReaders
{
    private readonly DashboardReader _reader = new(client);

    public Task<ICardReader> OpenAsync(CancellationToken ct) => Task.FromResult<ICardReader>(_reader);

    // There is only the one way to read here.
    public Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct) => OpenAsync(ct);
}
