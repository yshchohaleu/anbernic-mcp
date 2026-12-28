using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.Removal;

/// <summary>Plans taking files and folders off a card: what would go, shown before anything is removed.</summary>
public sealed class RemovalPlanner(
    DashboardClient client, DeviceState state, BackupStore backups, PendingChanges changes)
{
    private const int MaxListed = 500;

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
            apply: (_, _) => throw new NotImplementedException());
    }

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
