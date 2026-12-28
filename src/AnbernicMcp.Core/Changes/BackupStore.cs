using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Changes;

/// <summary>Copies of device files, kept on the PC.</summary>
public sealed class BackupStore(string backupDir, DashboardClient client, TimeProvider time)
{
    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    public string BackupDir => backupDir;

    /// <summary>A new folder for the files that one change is about to replace.</summary>
    public string NewReplacedFolder()
    {
        var stamp = time.GetLocalNow().ToString("yyyyMMdd-HHmmss");
        var folder = Path.Combine(backupDir, "replaced", stamp);
        for (var number = 2; Directory.Exists(folder); number++)
            folder = Path.Combine(backupDir, "replaced", $"{stamp}-{number}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Copies a device file to <c>folder/root/path</c> on the PC.</summary>
    public async Task KeepAsync(DevicePath file, string folder, CancellationToken ct)
    {
        var target = PathIn(folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        var partial = target + ".partial";
        await using (var copy = File.Create(partial))
            await client.DownloadAsync(file, copy, ct);
        File.Move(partial, target, overwrite: true);
    }

    /// <summary>Where the copy of a device file is kept below a folder on the PC.</summary>
    public static string PathIn(string folder, DevicePath file) =>
        Path.Combine([folder, file.Root, .. file.Relative.Split('/').Select(PcName)]);

    /// <summary>A device file name as Windows can store it.</summary>
    public static string PcName(string name)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (safe.EndsWith('.') || safe.EndsWith(' ')) safe += "_";
        return ReservedNames.Contains(safe.Split('.')[0], StringComparer.OrdinalIgnoreCase) ? "_" + safe : safe;
    }
}
