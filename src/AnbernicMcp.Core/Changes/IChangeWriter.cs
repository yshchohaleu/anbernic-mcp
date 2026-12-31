using AnbernicMcp.Device;

namespace AnbernicMcp.Changes;

/// <summary>The way one change reaches the handheld. Chosen when the change is applied, and kept to its end.</summary>
public interface IChangeWriter : IAsyncDisposable
{
    /// <summary>Throws when nothing can be written this way yet, as when the handheld is locked.</summary>
    Task EnsureReadyAsync(CancellationToken ct);

    /// <summary>Whether something was taken on the cable's word because Wi-Fi did not answer.</summary>
    bool WifiMissed { get; }

    /// <summary>Old files whose replacement is in place, and which could not be removed from the card.</summary>
    IReadOnlyList<DevicePath> Leftovers { get; }

    /// <summary>
    /// Makes a folder, with the ones missing above it, and then looks that it is there. Throws when it was there
    /// already.
    /// </summary>
    Task CreateFolderAsync(DevicePath folder, CancellationToken ct);

    /// <summary>Writes one file, keeping a copy on the PC of what it replaces.</summary>
    Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken ct);

    /// <summary>Copies several files, giving none its real name until all have arrived.</summary>
    /// <param name="beforeMoving">
    /// Checked once everything has arrived, which can be minutes after the change was verified. Throwing stops
    /// the copy with nothing changed.
    /// </param>
    Task StagedAsync(
        string changeId, IReadOnlyList<WriteItem> items, Func<CancellationToken, Task> beforeMoving,
        IProgress<TransferProgress>? progress, CancellationToken ct);

    /// <summary>Removes files of one folder, and then looks, once for all of them, that they are gone.</summary>
    /// <param name="deleted">Told of each file as soon as it has been asked for.</param>
    /// <param name="removed">Gets those that are gone, also when the call then fails.</param>
    Task RemoveFilesAsync(
        IReadOnlyList<DevicePath> files, Action<DevicePath> deleted, ICollection<DevicePath> removed,
        CancellationToken ct);

    /// <summary>Removes a folder only once it is empty. False when it still holds something.</summary>
    Task<bool> RemoveEmptyFolderAsync(DevicePath folder, CancellationToken ct);
}
