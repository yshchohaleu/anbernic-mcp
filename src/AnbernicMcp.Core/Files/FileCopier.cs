using AnbernicMcp.Changes;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Files;

public sealed record CopiedFile(string From, string To, long Bytes);

/// <summary>Copies a file of any size and kind from the handheld to this PC, as it is.</summary>
public sealed class FileCopier(ICardReaders readers, BackupStore backups)
{
    /// <param name="folder">Full path of a folder on this PC, or null for a new one among the backups.</param>
    public async Task<CopiedFile> CopyAsync(
        DevicePath file, string? folder, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folder)) folder = null;
        if (folder is not null && !Path.IsPathFullyQualified(folder))
            throw new AnbernicException(ErrorKind.Invalid, $"Give the full path of the folder '{folder}' on this PC.");

        await using var reader = await readers.OpenAsync(ct);
        var entry = await reader.FindAsync(file, ct)
            ?? throw new AnbernicException(ErrorKind.NotFound, $"There is no file {file} on the handheld.");
        if (entry.IsDirectory)
            throw new AnbernicException(ErrorKind.Invalid,
                $"{file} is a folder, and files are copied one at a time. Use list_files to see what is in it.");

        // Under the name it has on the card.
        file = file.Parent!.Combine(entry.Name);
        var name = BackupStore.PcName(entry.Name);
        if (folder is not null && Path.Exists(Path.Combine(folder, name)))
            throw new AnbernicException(ErrorKind.Refused,
                $"{Path.Combine(folder, name)} is already on this PC, and is not replaced. Choose another folder.");

        if (backups.FreeBytes(folder) is { } free && entry.Bytes > free)
            throw new AnbernicException(ErrorKind.NoSpace,
                $"This PC has {ByteSize.Format(free)} free where the copy goes ({folder ?? backups.BackupDir}) and " +
                $"{ByteSize.Format(entry.Bytes)} is needed.");

        var into = folder ?? backups.NewCopiedFolder();
        Directory.CreateDirectory(into);
        var target = Path.GetFullPath(Path.Combine(into, name));
        // A name of its own, so that nothing of the person's is written over.
        var partial = Path.Combine(into, $"anbernic-{Copies.NewId()}.partial");
        try
        {
            var meter = new DeviceWriter.Meter(progress, entry.Bytes);
            await using (var copy = new FileStream(partial, FileMode.CreateNew, FileAccess.Write))
                await reader.DownloadAsync(file, copy, ct, new DeviceWriter.Forward(
                    received => meter.Report(received, $"Copying {entry.Name} to this PC")));

            // Refuses when a file of that name has come meanwhile.
            File.Move(partial, target);
        }
        catch
        {
            Discard(partial, folder is null ? into : null);
            throw;
        }

        return new CopiedFile(file.ToString(), target, new FileInfo(target).Length);
    }

    /// <summary>Takes away what a failed copy left, as far as the PC lets it go: why it failed matters more.</summary>
    private static void Discard(string partial, string? madeFolder)
    {
        try
        {
            File.Delete(partial);
            if (madeFolder is not null) Directory.Delete(madeFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
