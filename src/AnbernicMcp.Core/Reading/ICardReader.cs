using System.Security.Cryptography;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Reading;

/// <summary>A way to look at what is on the handheld, opened for one call and closed after it.</summary>
public interface ICardReader : IAsyncDisposable
{
    bool OverUsb { get; }

    /// <summary>The cards that are in: "mmc", which is SD1, before "sdcard", which is SD2.</summary>
    Task<IReadOnlyList<string>> CardsAsync(CancellationToken ct);

    /// <summary>The contents of a folder, or null when there is no such folder.</summary>
    Task<Listing?> BrowseAsync(DevicePath folder, CancellationToken ct);

    /// <summary>One file or folder, or null.</summary>
    Task<FileEntry?> FindAsync(DevicePath path, CancellationToken ct);

    /// <summary>
    /// How many items a folder holds, or null when there is no such folder: quicker than listing them.
    /// </summary>
    Task<int?> CountAsync(DevicePath folder, CancellationToken ct);

    /// <summary>Downloads a whole file, reporting the bytes received so far.</summary>
    Task DownloadAsync(DevicePath file, Stream destination, CancellationToken ct, IProgress<long>? received = null);

    Task<byte[]> ReadStartAsync(DevicePath file, int maxBytes, CancellationToken ct);

    Task<byte[]> ReadTailAsync(DevicePath file, int maxBytes, CancellationToken ct);
}

public interface ICardReaders
{
    /// <summary>The best way there is now. The caller closes it.</summary>
    Task<ICardReader> OpenAsync(CancellationToken ct);

    /// <summary>The way a plan was read, so that it is checked the same way. The caller closes it.</summary>
    Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct);
}

/// <summary>What any reader can be asked, whichever way it goes.</summary>
public static class CardReading
{
    /// <summary>One file or folder, found in the listing of the folder that holds it.</summary>
    public static async Task<FileEntry?> FindListedAsync(
        this ICardReader reader, DevicePath path, CancellationToken ct) =>
        path.Parent is { } parent && await reader.BrowseAsync(parent, ct) is { } listing ? listing.Find(path) : null;

    /// <summary>The SHA-256 of a file on the handheld, read without holding the file in memory.</summary>
    public static async Task<byte[]> Sha256Async(this ICardReader reader, DevicePath file, CancellationToken ct)
    {
        using var hash = SHA256.Create();
        await using (var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write, leaveOpen: true))
            await reader.DownloadAsync(file, sink, ct);
        return hash.Hash!;
    }
}
