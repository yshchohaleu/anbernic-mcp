using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Removal;

/// <summary>
/// Takes files and folders off a card: shows what would go, and once that is approved, copies it to the PC
/// unless told not to, then removes it.
/// </summary>
public sealed class RemovalPlanner(
    DashboardClient client, DeviceState state, BackupStore backups, PendingChanges changes)
{
    private const int MaxListed = 500;
    private const int MaxNamed = 20;

    /// <summary>A file, or a link to something else, that would be removed.</summary>
    private sealed record Item(DevicePath Path, bool IsLink, long Bytes, DateTimeOffset Modified);

    /// <summary>What the named paths come to on the card as it is now.</summary>
    private sealed record Selection(
        IReadOnlyList<DevicePath> Named, IReadOnlyList<DevicePath> NamedFolders,
        IReadOnlyList<Item> Files, IReadOnlyList<DevicePath> Folders);

    public async Task<PlannedChange> PlanAsync(
        string card, IReadOnlyList<string> paths, bool keepCopy, CancellationToken ct)
    {
        string[] asked = [.. paths];
        var selected = await SelectAsync(card, asked, ct);

        var total = selected.Files.Where(file => !file.IsLink).Sum(file => file.Bytes);
        if (keepCopy && backups.FreeBytes() is { } free && total > free)
            throw new AnbernicException(ErrorKind.NoSpace,
                $"This PC has {ByteSize.Format(free)} free where the copies go ({backups.BackupDir}) and " +
                $"{ByteSize.Format(total)} is needed.");

        // What happens to the copy comes before any name, so that a shortened line cannot lose it.
        var summary =
            $"Remove {Count(selected.Files.Count, "file")} ({ByteSize.Format(total)}) from {card}, " +
            (keepCopy ? "keeping a copy on this PC: " : "NO COPY KEPT: ") +
            string.Join(", ", selected.Named.Select(path => path.Relative));

        // Run before anything is copied or removed: the card may have changed, or a game may have been started.
        async Task Unchanged(CancellationToken token)
        {
            Selection now;
            try
            {
                now = await SelectAsync(card, asked, token);
            }
            catch (AnbernicException e) when (e.Kind == ErrorKind.NotFound)
            {
                throw Changed(card);
            }

            if (!now.Files.SequenceEqual(selected.Files) || !now.Folders.SequenceEqual(selected.Folders))
                throw Changed(card);

            await state.EnsureInMenusAsync(token);
        }

        return changes.Add(
            summary,
            Details(selected, keepCopy),
            verify: Unchanged,
            apply: (context, token) => RemoveAsync(card, selected, keepCopy, Unchanged, context.Progress, token));
    }

    private async Task<string> RemoveAsync(
        string card, Selection selected, bool keepCopy, Func<CancellationToken, Task> unchanged,
        IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        string? copies = null;
        if (keepCopy)
        {
            try
            {
                copies = backups.NewRemovedFolder();
                await CopyAsync(selected.Files, copies, progress, ct);
                // Copying can take minutes.
                await unchanged(ct);
            }
            catch (Exception e) when (e is AnbernicException or IOException or UnauthorizedAccessException)
            {
                throw DeviceWriter.Untouched(e);
            }
        }

        ct.ThrowIfCancellationRequested();

        // Giving up from here on would leave a game with some of its files gone.
        var files = selected.Files.OrderBy(file => Rank(file.Path)).Select(file => file.Path).ToList();
        var deepest = selected.Folders.OrderByDescending(folder => folder.Relative.Count(c => c == '/')).ToList();
        var pending = files.Concat(deepest).ToList();
        var kept = new List<DevicePath>();
        var done = 0;
        try
        {
            foreach (var file in files)
            {
                await client.RemoveFileAsync(file, CancellationToken.None);
                done++;
            }

            foreach (var folder in deepest)
            {
                if (!await client.RemoveEmptyFolderAsync(folder, CancellationToken.None)) kept.Add(folder);
                done++;
            }
        }
        catch (AnbernicException e)
        {
            throw new AnbernicException(e.Kind,
                $"The removal stopped part way through. {e.Message} " +
                $"Removed: {Names(pending.Take(done).Except(kept).ToList())}. " +
                $"Not removed: {Names(pending.Skip(done).ToList())}. " +
                (copies is null ? "" : $"Copies of all the files are in {copies}. ") +
                "Plan it again to finish.", e);
        }

        var total = selected.Files.Where(file => !file.IsLink).Sum(file => file.Bytes);
        return $"Removed {Count(files.Count, "file")} ({ByteSize.Format(total)}) from {card}." +
               (copies is null ? " No copy was kept." : $" Copies are in {copies}.") +
               (kept.Count == 0 ? "" : $" Left in place, because something new is in it: {Names(kept)}.");
    }

    private async Task CopyAsync(
        IReadOnlyList<Item> files, string folder, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var copied = files.Where(file => !file.IsLink).ToList();
        var targets = BackupStore.PathsIn(folder, [.. copied.Select(file => file.Path)]);
        var meter = new DeviceWriter.Meter(progress, copied.Sum(file => file.Bytes));
        long before = 0;
        for (var index = 0; index < copied.Count; index++)
        {
            var file = copied[index];
            var message = $"Copying {file.Path.Name} to this PC ({index + 1} of {copied.Count})";
            var offset = before;
            await backups.KeepAsAsync(file.Path, targets[index], ct,
                new DeviceWriter.Forward(received => meter.Report(offset + received, message)));

            if (new FileInfo(targets[index]).Length != file.Bytes)
                throw new AnbernicException(ErrorKind.Refused,
                    $"{file.Path} arrived with the wrong size; it may have changed meanwhile.");

            before += file.Bytes;
            meter.Report(before, message);
        }
    }

    /// <summary>Files that name others go first, so that a menu never shows a game that is not all there.</summary>
    private static int Rank(DevicePath file) => System.IO.Path.GetExtension(file.Name).ToLowerInvariant() switch
    {
        ".m3u" or ".sh" => 0,
        ".cue" or ".gdi" => 1,
        _ => 2,
    };

    private static string Names(IReadOnlyList<DevicePath> paths) =>
        paths.Count == 0 ? "nothing" :
        string.Join(", ", paths.Take(MaxNamed)) +
        (paths.Count > MaxNamed ? $" and {paths.Count - MaxNamed} more" : "");

    private List<string> Details(Selection selected, bool keepCopy)
    {
        var lines = selected.NamedFolders.Select(folder => $"folder {folder} (removed once empty)").ToList();

        lines.AddRange(selected.Files.Take(MaxListed).Select(file => file.IsLink
            ? $"remove {file.Path} (a link; not copied)"
            : $"remove {file.Path} ({ByteSize.Format(file.Bytes)})"));

        lines.AddRange(selected.Files.Skip(MaxListed)
            .GroupBy(file => file.Path.Parent!.ToString())
            .Select(folder => $"and {Count(folder.Count(), "more file")} " +
                              $"({ByteSize.Format(folder.Sum(file => file.Bytes))}) in {folder.Key}"));

        lines.Add(keepCopy
            ? $"copies go under {Path.Combine(backups.BackupDir, "removed")}"
            : "No copy is kept. This cannot be undone.");

        return lines;
    }

    private async Task<Selection> SelectAsync(string card, IReadOnlyList<string> paths, CancellationToken ct)
    {
        if (paths.Count == 0)
            throw new AnbernicException(ErrorKind.Invalid, "Name at least one file or folder.");

        var listings = new Dictionary<DevicePath, Listing?>();
        var named = new List<DevicePath>();
        var namedFolders = new List<DevicePath>();
        var folders = new HashSet<DevicePath>();
        var files = new Dictionary<DevicePath, Item>();

        foreach (var given in paths)
        {
            var wanted = DevicePath.Of(card, given.TrimEnd('/'));
            wanted.EnsureRemovable();

            var (path, entry) = await ResolveAsync(wanted, listings, ct);
            if (!named.Contains(path)) named.Add(path);

            if (entry.IsDirectory && !entry.IsLink)
            {
                if (path.IsMainFolder)
                    throw new AnbernicException(ErrorKind.Refused,
                        $"Refusing to remove {path}: it is one of the card's main folders. Name what is inside it.");

                if (!namedFolders.Contains(path)) namedFolders.Add(path);
                await WalkAsync(path, listings, folders, files, ct);
            }
            else
            {
                files[path] = new Item(path, entry.IsLink, entry.Bytes, entry.Modified);
            }
        }

        return new Selection(
            named, namedFolders,
            [.. files.Values.OrderBy(file => file.Path.Relative, StringComparer.Ordinal)],
            [.. folders.OrderBy(folder => folder.Relative, StringComparer.Ordinal)]);
    }

    /// <summary>The path under the names the card has, one folder at a time, and what is there.</summary>
    private async Task<(DevicePath Path, FileEntry Entry)> ResolveAsync(
        DevicePath wanted, Dictionary<DevicePath, Listing?> listings, CancellationToken ct)
    {
        var path = DevicePath.Of(wanted.Root);
        FileEntry? entry = null;
        foreach (var name in wanted.Relative.Split('/'))
        {
            if (entry is { IsLink: true })
                throw new AnbernicException(ErrorKind.Refused,
                    $"{path} is a link, so what is behind it is not removed through it.");

            var items = (await ListAsync(path, listings, ct))?.Items ?? [];
            entry = items.FirstOrDefault(item => item.Name == name)
                ?? items.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new AnbernicException(ErrorKind.NotFound, $"There is no {wanted} on the handheld.");
            path = path.Combine(entry.Name);
        }

        return (path, entry!);
    }

    private async Task WalkAsync(
        DevicePath folder, Dictionary<DevicePath, Listing?> listings,
        HashSet<DevicePath> folders, Dictionary<DevicePath, Item> files, CancellationToken ct)
    {
        folders.Add(folder);
        if (await ListAsync(folder, listings, ct) is not { } listing) return;

        foreach (var entry in listing.Items)
        {
            var path = folder.Combine(entry.Name);
            // A link is removed itself and never followed.
            if (entry.IsDirectory && !entry.IsLink) await WalkAsync(path, listings, folders, files, ct);
            else files[path] = new Item(path, entry.IsLink, entry.Bytes, entry.Modified);
        }
    }

    private async Task<Listing?> ListAsync(
        DevicePath folder, Dictionary<DevicePath, Listing?> listings, CancellationToken ct)
    {
        if (!listings.TryGetValue(folder, out var listing))
            listings[folder] = listing = await client.BrowseAsync(folder, ct);
        return listing;
    }

    private static string Count(int count, string thing) => $"{count} {thing}{(count == 1 ? "" : "s")}";

    private static AnbernicException Changed(string card) => new(ErrorKind.Refused,
        $"What was to be removed from {card} has changed since the removal was planned. Plan it again.");
}
