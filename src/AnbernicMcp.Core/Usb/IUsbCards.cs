using AnbernicMcp.Device;

namespace AnbernicMcp.Usb;

public sealed record UsbEntry(string Name, bool IsDirectory, long Bytes, DateTimeOffset Modified);

/// <summary>The handheld on the USB cable, when there is one.</summary>
public interface IUsbHandheld
{
    /// <summary>A new connection for one change, or null when no handheld is on the cable.</summary>
    Task<IUsbCards?> OpenAsync(CancellationToken ct);
}

/// <summary>There is no USB here.</summary>
public sealed class NoUsb : IUsbHandheld
{
    public Task<IUsbCards?> OpenAsync(CancellationToken ct) => Task.FromResult<IUsbCards?>(null);
}

/// <summary>
/// The cards over one USB connection, open for one change. Every failure is an AnbernicException, and giving up is
/// an OperationCanceledException.
/// </summary>
public interface IUsbCards : IAsyncDisposable
{
    string Manufacturer { get; }

    string Model { get; }

    /// <summary>The size of "mmc" (SD1) or "sdcard" (SD2), or null when it is not there.</summary>
    long? Capacity(string card);

    /// <summary>The room left on a card, or null when it is not there.</summary>
    long? FreeBytes(string card);

    /// <summary>What a folder holds, or null when there is no such folder.</summary>
    Task<IReadOnlyList<UsbEntry>?> ListAsync(DevicePath folder, CancellationToken ct);

    /// <summary>Writes a file into destination, reporting the bytes so far. No such file is NotFound.</summary>
    Task DownloadAsync(DevicePath file, Stream destination, IProgress<long>? received, CancellationToken ct);

    Task CreateFolderAsync(DevicePath folder, CancellationToken ct);

    /// <summary>Sends a new file. A name already there is refused.</summary>
    Task SendAsync(DevicePath file, Stream content, long length, IProgress<long>? sent, CancellationToken ct);

    Task RenameAsync(DevicePath item, string newName, CancellationToken ct);

    /// <summary>A file that is already gone is fine; a card that is gone is not. A folder is refused.</summary>
    Task DeleteFileAsync(DevicePath file, CancellationToken ct);

    /// <summary>A folder that is already gone is fine. One with something in it is refused.</summary>
    Task DeleteEmptyFolderAsync(DevicePath folder, CancellationToken ct);

    /// <summary>
    /// Removes the server's own staging folder, MUOS/anbernic-staging, with what is in it. No folder is fine.
    /// </summary>
    Task DeleteStagingAsync(DevicePath folder, CancellationToken ct);
}
