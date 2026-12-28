using System.Security.Cryptography;
using System.Text.Json;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Saves;

public sealed record BackupFile(string Root, string Path, long Bytes, DateTimeOffset Modified, string Sha256);

public sealed record BackupManifest(DateTimeOffset CreatedAt, bool GameWasRunning, IReadOnlyList<BackupFile> Files);

public sealed record BackupInfo(string Name, DateTimeOffset CreatedAt, int Files, long Bytes, bool GameWasRunning);

/// <summary>Copies of the handheld's saves, kept on the PC.</summary>
public sealed class SaveBackups(
    DashboardClient client, CardLayout layout, DeviceState state, BackupStore backups, TimeProvider time)
{
    private const string Manifest = "manifest.json";
    private const string Partial = ".partial";

    /// <summary>The folders under MUOS that hold saves, and the location that decides which card is in use.</summary>
    private static readonly (string Location, string Folder)[] Saved =
        [("save", ""), ("pickles", "sram"), ("pickles", "state")];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private string Root => System.IO.Path.Combine(backups.BackupDir, "saves");

    public async Task<BackupInfo> CreateAsync(IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var running = (await state.ReadAsync(ct)).Content is not null;

        var found = new List<(DevicePath Path, FileEntry Entry)>();
        foreach (var (location, folder) in Saved)
        {
            var at = await layout.LocateAsync(location, ct);
            await WalkAsync(folder.Length == 0 ? at : at.Combine(folder), found, ct);
        }

        var name = NewName();
        var work = System.IO.Path.Combine(Root, name + Partial);
        Directory.CreateDirectory(work);

        var total = found.Sum(file => file.Entry.Bytes);
        long done = 0;
        var files = new List<BackupFile>();
        foreach (var (path, entry) in found)
        {
            await backups.KeepAsync(path, work, ct);

            var copy = BackupStore.PathIn(work, path);
            await using (var content = File.OpenRead(copy))
                files.Add(new BackupFile(path.Root, path.Relative, content.Length, entry.Modified,
                    Convert.ToHexStringLower(await SHA256.HashDataAsync(content, ct))));

            done += entry.Bytes;
            progress?.Report(new TransferProgress(done, total, $"Backed up {path.Name}"));
        }

        var manifest = new BackupManifest(time.GetUtcNow(), running, files);
        await File.WriteAllTextAsync(
            System.IO.Path.Combine(work, Manifest), JsonSerializer.Serialize(manifest, Json), ct);
        Directory.Move(work, System.IO.Path.Combine(Root, name));
        return Info(name, manifest);
    }

    /// <summary>Complete backups, newest first.</summary>
    public IReadOnlyList<BackupInfo> List() => !Directory.Exists(Root)
        ? []
        :
        [
            .. Directory.EnumerateDirectories(Root)
                .Where(folder => !folder.EndsWith(Partial, StringComparison.Ordinal))
                .Select(folder => ReadManifest(folder) is { } manifest
                    ? Info(System.IO.Path.GetFileName(folder), manifest)
                    : null)
                .OfType<BackupInfo>()
                .OrderByDescending(backup => backup.CreatedAt)
                .ThenByDescending(backup => backup.Name, StringComparer.Ordinal),
        ];

    /// <summary>The manifest of a backup folder, or null when it has none that can be read.</summary>
    public static BackupManifest? ReadManifest(string folder)
    {
        var file = System.IO.Path.Combine(folder, Manifest);
        if (!File.Exists(file)) return null;
        try
        {
            return JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(file), Json) is { Files: not null } read
                ? read
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static BackupInfo Info(string name, BackupManifest manifest) => new(
        name, manifest.CreatedAt, manifest.Files.Count, manifest.Files.Sum(file => file.Bytes), manifest.GameWasRunning);

    private string NewName()
    {
        var stamp = time.GetLocalNow().ToString("yyyy-MM-dd_HHmmss");
        var name = stamp;
        for (var number = 2;
             Directory.Exists(System.IO.Path.Combine(Root, name)) ||
             Directory.Exists(System.IO.Path.Combine(Root, name + Partial));
             number++)
            name = $"{stamp}-{number}";
        return name;
    }

    private async Task WalkAsync(DevicePath folder, List<(DevicePath, FileEntry)> found, CancellationToken ct)
    {
        if (await client.BrowseAsync(folder, ct) is not { } listing) return;

        // Links are left out: they would copy what is elsewhere, or go round in a circle.
        foreach (var item in listing.Items.Where(item => !item.IsLink))
        {
            var path = folder.Combine(item.Name);
            if (item.IsDirectory) await WalkAsync(path, found, ct);
            else found.Add((path, item));
        }
    }
}
