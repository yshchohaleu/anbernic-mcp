using System.Security.Cryptography;
using System.Text.Json;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Saves;

public sealed record BackupFile(string Root, string Path, long Bytes, DateTimeOffset Modified, string Sha256);

public sealed record BackupManifest(DateTimeOffset CreatedAt, bool? GameWasRunning, IReadOnlyList<BackupFile> Files);

public sealed record BackupInfo(string Name, DateTimeOffset CreatedAt, int Files, long Bytes, bool? GameWasRunning);

/// <summary>Copies of the handheld's saves, kept on the PC.</summary>
public sealed class SaveBackups(
    ICardReaders readers, CardLayout layout, Menus menus, BackupStore backups,
    PendingChanges changes, TimeProvider time)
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
        await using var reader = await readers.OpenAsync(ct);
        var running = await menus.GameRunningAsync(reader.OverUsb, ct);
        var found = new List<(DevicePath Path, FileEntry Entry)>();
        foreach (var (location, folder) in Saved)
        {
            var at = await layout.LocateAsync(reader, location, ct);
            await WalkAsync(reader, folder.Length == 0 ? at : at.Combine(folder), found, ct);
        }

        var name = NewName();
        var work = System.IO.Path.Combine(Root, name + Partial);
        Directory.CreateDirectory(work);

        var total = found.Sum(file => file.Entry.Bytes);
        long done = 0;
        var files = new List<BackupFile>();
        foreach (var (path, entry) in found)
        {
            await backups.KeepAsync(reader, path, work, ct);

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

    /// <summary>A save in a backup, where it goes now, and what is there.</summary>
    private sealed record Restored(BackupFile Saved, string Copy, DevicePath Destination, FileEntry? There);

    /// <summary>Plans putting saves back: only the files that differ, and nothing is removed.</summary>
    public async Task<PlannedChange> PlanRestoreAsync(string backup, string? only, CancellationToken ct)
    {
        var folder = BackupFolder(backup);
        var manifest = ReadManifest(folder)
            ?? throw new AnbernicException(ErrorKind.NotFound,
                $"There is no backup called '{backup}'. Use list_backups.");

        var prefix = only?.Trim().TrimEnd('/');
        var chosen = manifest.Files
            .Where(file => string.IsNullOrEmpty(prefix) ||
                           file.Path.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                           file.Path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (chosen.Count == 0)
            throw new AnbernicException(ErrorKind.NotFound, string.IsNullOrEmpty(prefix)
                ? $"The backup '{backup}' holds no saves."
                : $"Nothing in the backup '{backup}' is under '{prefix}'.");

        await using var reader = await readers.OpenAsync(ct);
        var differing = new List<Restored>();
        var skipped = new List<string>();
        var cards = new Dictionary<string, string>();
        var listings = new Dictionary<string, Listing?>();
        foreach (var file in chosen)
        {
            var location = Location(file);
            if (!cards.TryGetValue(location, out var card))
                cards[location] = card = (await layout.LocateAsync(reader, location, ct)).Root;

            var destination = DevicePath.Of(card, file.Path);
            if (file.Path.Split('/').Any(segment => segment.StartsWith('.')))
            {
                skipped.Add($"left out {destination}: names starting with a dot cannot be written");
                continue;
            }

            var copy = BackupStore.PathIn(folder, DevicePath.Of(file.Root, file.Path));
            await CheckCopyAsync(file, copy, ct);

            var parent = destination.Parent!;
            if (!listings.TryGetValue(parent.ToString(), out var listing))
                listings[parent.ToString()] = listing = await reader.BrowseAsync(parent, ct);
            var there = listing?.Items.FirstOrDefault(item =>
                item.Name.Equals(destination.Name, StringComparison.OrdinalIgnoreCase));
            if (there is not null) destination = parent.Combine(there.Name);

            if (there is not null && there.Bytes == file.Bytes && await SameAsync(reader, destination, file.Sha256, ct))
                continue;

            differing.Add(new Restored(file, copy, destination, there));
        }

        if (differing.Count == 0)
            throw new AnbernicException(ErrorKind.Refused,
                "There is nothing to restore: the saves on the handheld already match the backup.");

        var replaced = differing.Count(file => file.There is not null);
        var added = differing.Count - replaced;
        var summary =
            $"Restore saves from {Local(manifest.CreatedAt)}: " +
            (replaced == 0 ? "replaces nothing" : $"replaces {replaced} file{(replaced == 1 ? "" : "s")}") +
            $", adds {(added == 0 ? "nothing" : added.ToString())}" +
            (string.IsNullOrEmpty(prefix) ? "" : $" (only {prefix})");

        var details = differing.Select(file => file.There is { } there
            ? $"replace {file.Destination} (on the handheld: {there.Bytes} B, {Local(there.Modified)}; " +
              $"from the backup: {file.Saved.Bytes} B, {Local(file.Saved.Modified)})"
            : $"add {file.Destination} ({file.Saved.Bytes} B, {Local(file.Saved.Modified)})").ToList();
        details.AddRange(differing
            .Where(file => file.Destination.Root != file.Saved.Root)
            .Select(file => $"{file.Saved.Path} was on {file.Saved.Root} when backed up; " +
                            $"the handheld now keeps it on {file.Destination.Root}"));
        details.AddRange(skipped);

        // Run before anything is copied, and again once it has all arrived: a game may have been started meanwhile.
        async Task Unchanged(ApplyContext context, CancellationToken token)
        {
            foreach (var file in differing)
            {
                var now = await context.Reader.FindAsync(file.Destination, token);
                if (now?.Bytes != file.There?.Bytes || now?.Modified != file.There?.Modified)
                    throw new AnbernicException(ErrorKind.Refused,
                        $"{file.Destination} has changed since the restore was planned. Plan it again.");
                await CheckCopyAsync(file.Saved, file.Copy, token);
            }

            await menus.EnsureAsync(context, token);
        }

        return await changes.AddAsync(
            summary,
            [.. details, .. await menus.PlanNotesAsync(reader.OverUsb, ct)],
            [.. differing.Select(file => file.Destination)],
            reader.OverUsb,
            verify: Unchanged,
            apply: async (context, token) =>
            {
                await context.Writer.StagedAsync(context.ChangeId,
                    [.. differing.Select(file => new WriteItem(
                        file.Destination, file.Saved.Bytes, CopyStage.Data, () => File.OpenRead(file.Copy)))],
                    again => Unchanged(context, again), context.Progress, token);
                return "Restored: " + string.Join(", ", differing.Select(file => file.Destination.ToString())) + ".";
            },
            ct: ct);
    }

    /// <summary>The folder of a backup named as list_backups names them.</summary>
    private string BackupFolder(string name)
    {
        // A backslash separates folders only on Windows, and is refused everywhere.
        if (name.Length == 0 || name is "." or ".." || name.Contains('\\') ||
            name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 ||
            name.EndsWith(Partial, StringComparison.Ordinal))
            throw new AnbernicException(ErrorKind.Invalid,
                $"'{name}' is not a backup name. Use one from list_backups.");
        return System.IO.Path.Combine(Root, name);
    }

    /// <summary>Which of the handheld's locations a save belongs to. A manifest may name nothing else.</summary>
    private static string Location(BackupFile file) =>
        file.Root is "mmc" or "sdcard" && file.Path.StartsWith("MUOS/save/", StringComparison.Ordinal) ? "save" :
        file.Root is "mmc" or "sdcard" && file.Path.StartsWith("MUOS/pickles/", StringComparison.Ordinal) ? "pickles" :
        throw new AnbernicException(ErrorKind.Refused,
            $"The backup lists '{file.Root}/{file.Path}', which is not a save. Its manifest has been altered.");

    private static async Task CheckCopyAsync(BackupFile file, string copy, CancellationToken ct)
    {
        if (File.Exists(copy))
        {
            await using var content = File.OpenRead(copy);
            if (Convert.ToHexStringLower(await SHA256.HashDataAsync(content, ct))
                .Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                return;
        }

        throw new AnbernicException(ErrorKind.Refused,
            $"The backup copy of {file.Path} is missing or damaged, so nothing will be restored from it.");
    }

    private static async Task<bool> SameAsync(ICardReader reader, DevicePath file, string sha256, CancellationToken ct) =>
        Convert.ToHexStringLower(await reader.Sha256Async(file, ct)).Equals(sha256, StringComparison.OrdinalIgnoreCase);

    private string Local(DateTimeOffset moment) =>
        TimeZoneInfo.ConvertTime(moment, time.LocalTimeZone).ToString("yyyy-MM-dd HH:mm");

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

    private static async Task WalkAsync(
        ICardReader reader, DevicePath folder, List<(DevicePath, FileEntry)> found, CancellationToken ct)
    {
        if (await reader.BrowseAsync(folder, ct) is not { } listing) return;

        // Links are left out: they would copy what is elsewhere, or go round in a circle. So is what a change over
        // USB left: half a save is not a save, and one set aside is the save that was replaced.
        foreach (var item in listing.Items.Where(item => !item.IsLink))
        {
            var path = folder.Combine(item.Name);
            if (item.IsDirectory) await WalkAsync(reader, path, found, ct);
            else if (!PartFile.Is(item.Name) && !PartFile.IsAside(item.Name)) found.Add((path, item));
        }
    }
}
