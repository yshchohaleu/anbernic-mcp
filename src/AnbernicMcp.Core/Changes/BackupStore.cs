using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Changes;

/// <summary>Copies of device files, kept on the PC.</summary>
public sealed class BackupStore(string backupDir, TimeProvider time, Func<long?>? freeBytes = null)
{
    private const string Partial = ".partial";

    private const string NotInWindowsNames = "\"<>|:*?\\/";

    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    public string BackupDir => backupDir;

    /// <summary>A new folder for the files that one change is about to replace.</summary>
    public string NewReplacedFolder() => NewFolder("replaced");

    /// <summary>A new folder for the files that one removal is about to take off the handheld.</summary>
    public string NewRemovedFolder() => NewFolder("removed");

    /// <summary>A new folder for a file that is copied to this PC.</summary>
    public string NewCopiedFolder() => NewFolder("copied");

    private string NewFolder(string kind)
    {
        var stamp = time.GetLocalNow().ToString("yyyyMMdd-HHmmss");
        var folder = Path.Combine(backupDir, kind, stamp);
        for (var number = 2; Directory.Exists(folder); number++)
            folder = Path.Combine(backupDir, kind, $"{stamp}-{number}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Room for copies in a folder on this PC, or else in the backup folder. Null when the PC cannot say, as for a
    /// network share.
    /// </summary>
    public long? FreeBytes(string? folder = null) =>
        freeBytes is null ? DriveFreeBytes(folder ?? backupDir) : freeBytes();

    private static long? DriveFreeBytes(string folder)
    {
        try
        {
            folder = Path.GetFullPath(folder);
            if (OperatingSystem.IsWindows()) return new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;

            // Elsewhere a drive can be mounted at any folder, so the folder itself is asked, or what will hold it.
            while (!Directory.Exists(folder) && Path.GetDirectoryName(folder) is { } parent) folder = parent;
            return new DriveInfo(folder).AvailableFreeSpace;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // A copy that does not fit fails by itself.
            return null;
        }
    }

    /// <summary>Copies a device file to <c>folder/root/path</c> on the PC.</summary>
    public Task KeepAsync(ICardReader reader, DevicePath file, string folder, CancellationToken ct) =>
        KeepAsAsync(reader, file, PathIn(folder, file), ct);

    /// <summary>Copies a device file to a chosen file on the PC, saying how many bytes have arrived.</summary>
    public async Task KeepAsAsync(
        ICardReader reader, DevicePath file, string target, CancellationToken ct, IProgress<long>? received = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        var partial = target + Partial;
        await using (var copy = File.Create(partial))
            await reader.DownloadAsync(file, copy, ct, received);
        File.Move(partial, target, overwrite: true);
    }

    /// <summary>
    /// A file below a folder on the PC for each device file, in order, no two the same. Names that differ on the
    /// handheld can be one name to Windows.
    /// </summary>
    public static IReadOnlyList<string> PathsIn(string folder, IReadOnlyList<DevicePath> files)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new List<string>(files.Count);
        foreach (var file in files)
        {
            var wanted = PathIn(folder, file);
            var target = wanted;
            // A copy is written as <target>.partial first, so that name has to be free as well.
            for (var number = 2; taken.Contains(target) || taken.Contains(target + Partial); number++)
                target = Path.Combine(Path.GetDirectoryName(wanted)!,
                    $"{Path.GetFileNameWithoutExtension(wanted)} ({number}){Path.GetExtension(wanted)}");

            taken.Add(target);
            taken.Add(target + Partial);
            targets.Add(target);
        }

        return targets;
    }

    /// <summary>Where the copy of a device file is kept below a folder on the PC.</summary>
    public static string PathIn(string folder, DevicePath file) =>
        Path.Combine([folder, file.Root, .. file.Relative.Split('/').Select(PcName)]);

    /// <summary>
    /// A device file name as Windows can store it. The same on every PC, so that a backup folder can move between
    /// Windows and Linux.
    /// </summary>
    public static string PcName(string name)
    {
        var safe = string.Concat(name.Select(c => c < ' ' || NotInWindowsNames.Contains(c) ? '_' : c));
        if (safe.EndsWith('.') || safe.EndsWith(' ')) safe += "_";
        return ReservedNames.Contains(safe.Split('.')[0], StringComparer.OrdinalIgnoreCase) ? "_" + safe : safe;
    }
}
