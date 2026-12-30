using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Removal;

/// <summary>
/// Takes files and folders off a card: shows what would go, and once that is approved, copies it to the PC
/// unless told not to, then removes it.
/// </summary>
public sealed class RemovalPlanner(
    ICardReaders readers, Menus menus, BackupStore backups, PendingChanges changes,
    TimeSpan? renewEvery = null)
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
        await using var reader = await readers.OpenAsync(ct);
        var selected = await SelectAsync(reader, card, asked, ct);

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
        async Task Unchanged(ApplyContext context, CancellationToken token)
        {
            await menus.EnsureAsync(context, token);

            // The listing comes last, so that nothing written while the menus were awaited goes unseen.
            Selection now;
            try
            {
                now = await SelectAsync(context.Reader, card, asked, token);
            }
            catch (AnbernicException e) when (e.Kind == ErrorKind.NotFound)
            {
                throw Changed(card);
            }

            if (!now.Files.SequenceEqual(selected.Files) || !now.Folders.SequenceEqual(selected.Folders))
                throw Changed(card);
        }

        return await changes.AddAsync(
            summary,
            [.. Details(selected, keepCopy), .. await menus.PlanNotesAsync(reader.OverUsb, ct)],
            [.. selected.Files.Select(file => file.Path), .. selected.Folders],
            reader.OverUsb,
            verify: Unchanged,
            apply: (context, token) => RemoveAsync(context, card, selected, keepCopy, Unchanged, token),
            ct: ct);
    }

    private async Task<string> RemoveAsync(
        ApplyContext context, string card, Selection selected, bool keepCopy,
        Func<ApplyContext, CancellationToken, Task> unchanged, CancellationToken ct)
    {
        var (writer, reader, progress) = (context.Writer, context.Reader, context.Progress);
        string? copies = null;
        long copied = 0;
        if (keepCopy)
        {
            var complete = false;
            try
            {
                copies = backups.NewRemovedFolder();
                await StayingReadyAsync(writer, () => CopyAsync(reader, selected.Files, copies, progress, ct), ct);
                complete = true;
                copied = selected.Files.Where(file => !file.IsLink).Sum(file => file.Bytes);

                // Copying can take minutes: the card, the game or the session may not be what they were.
                await unchanged(context, ct);
                await writer.EnsureReadyAsync(ct);
                ct.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Nobody would be told where it is.
                if (copies is not null) Discard(copies);
                throw;
            }
            catch (Exception e) when (e is AnbernicException or IOException or UnauthorizedAccessException)
            {
                var untouched = DeviceWriter.Untouched(e);
                var note =
                    copies is null ? null :
                    complete ? $"The copies made for it are in {copies}." :
                    Discard(copies) ? null : $"An unfinished copy is still in {copies}.";
                throw note is null
                    ? untouched
                    : new AnbernicException(untouched.Kind, $"{untouched.Message} {note}", e);
            }
        }

        ct.ThrowIfCancellationRequested();

        // Giving up from here on would leave a game with some of its files gone.
        // Folder by folder within each rank, so that one listing serves the files that go together.
        var files = selected.Files
            .OrderBy(file => Rank(file.Path))
            .ThenBy(file => file.Path.Parent!.Relative, StringComparer.Ordinal)
            .ToList();
        var deepest = selected.Folders.OrderByDescending(folder => folder.Relative.Count(c => c == '/')).ToList();
        var pending = files.Select(file => file.Path).Concat(deepest).ToList();
        var changed = new List<DevicePath>();
        var kept = new List<DevicePath>();
        var gone = new List<DevicePath>();

        // The copy counted bytes; from here each file counts one more.
        var meter = new DeviceWriter.Meter(progress, copied + files.Count);
        var asked = 0;
        var cable = context.OverUsb ? " over USB, do not unplug" : "";
        void Deleted(DevicePath file)
        {
            asked++;
            meter.Report(copied + asked, $"Removing {file.Name}{cable} ({asked} of {files.Count})");
        }

        try
        {
            foreach (var together in ByFolder(files))
            {
                // Deleting takes a while too, so each folder is looked at again just before its files go.
                var there = await reader.BrowseAsync(together[0].Path.Parent!, CancellationToken.None);
                var same = new List<DevicePath>();
                foreach (var file in together)
                    (HasChanged(file, there) ? changed : same).Add(file.Path);

                await writer.RemoveFilesAsync(same, Deleted, gone, CancellationToken.None);
            }

            foreach (var folder in deepest)
                (await writer.RemoveEmptyFolderAsync(folder, CancellationToken.None) ? gone : kept).Add(folder);
        }
        catch (AnbernicException e)
        {
            throw new AnbernicException(e.Kind,
                $"The removal stopped part way through. {e.Message} " +
                $"Removed: {Names(gone)}. " +
                $"Not removed: {Names(pending.Except(gone).ToList())}. " +
                (copies is null ? "" : $"Copies of all the files are in {copies}. ") +
                "Plan it again to finish.", e);
        }

        var removed = files.Where(file => !changed.Contains(file.Path)).ToList();
        var total = removed.Where(file => !file.IsLink).Sum(file => file.Bytes);
        return $"Removed {Count(removed.Count, "file")} ({ByteSize.Format(total)}) from {card}." +
               (copies is null ? " No copy was kept." : $" Copies are in {copies}.") +
               (changed.Count == 0 ? "" : $" Left in place, changed since the removal was planned: {Names(changed)}.") +
               (kept.Count == 0 ? "" : $" Folders left in place, because something is still in them: {Names(kept)}.");
    }

    /// <summary>
    /// Whether what is listed under a planned file's name is something else now. A folder there would be deleted
    /// with everything in it. A file no longer listed is left to the delete, which also notices a missing card.
    /// </summary>
    private static bool HasChanged(Item planned, Listing? there) =>
        there?.Items.FirstOrDefault(item => item.Name == planned.Path.Name) is { } now &&
        (now.IsLink != planned.IsLink || (now.IsDirectory && !now.IsLink) ||
         now.Bytes != planned.Bytes || now.Modified != planned.Modified);

    // Only changes and asking about the lock keep a session alive. It ends after 30 minutes without either, and
    // copying is neither.
    private async Task StayingReadyAsync(IChangeWriter writer, Func<Task> work, CancellationToken ct)
    {
        using var finished = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var renewing = RenewAsync(writer, finished.Token);
        try
        {
            await work();
        }
        finally
        {
            await finished.CancelAsync();
            await renewing;
        }
    }

    private async Task RenewAsync(IChangeWriter writer, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(renewEvery ?? TimeSpan.FromMinutes(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    await writer.EnsureReadyAsync(ct);
                }
                catch (AnbernicException)
                {
                    // The checks after the copy meet the same thing and say so.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The work is over.
        }
    }

    /// <summary>Deletes copies that no removal came of. False when the PC would not let them go.</summary>
    private static bool Discard(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task CopyAsync(
        ICardReader reader, IReadOnlyList<Item> files, string folder, IProgress<TransferProgress>? progress,
        CancellationToken ct)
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
            await backups.KeepAsAsync(reader, file.Path, targets[index], ct,
                new DeviceWriter.Forward(received => meter.Report(offset + received, message)));

            if (new FileInfo(targets[index]).Length != file.Bytes)
                throw new AnbernicException(ErrorKind.Refused,
                    $"{file.Path} arrived with the wrong size; it may have changed meanwhile.");

            before += file.Bytes;
            meter.Report(before, message);
        }
    }

    // Files next to each other in the order that are in one folder, so that they are looked at together.
    private static IEnumerable<IReadOnlyList<Item>> ByFolder(IReadOnlyList<Item> files)
    {
        var start = 0;
        for (var index = 1; index <= files.Count; index++)
        {
            if (index < files.Count && files[index].Path.Parent == files[start].Path.Parent) continue;

            yield return [.. files.Skip(start).Take(index - start)];
            start = index;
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

    private static async Task<Selection> SelectAsync(
        ICardReader reader, string card, IReadOnlyList<string> paths, CancellationToken ct)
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

            var (path, entry) = await ResolveAsync(reader, wanted, listings, ct);
            if (!named.Contains(path)) named.Add(path);

            if (entry.IsDirectory && !entry.IsLink)
            {
                if (path.IsMainFolder)
                    throw new AnbernicException(ErrorKind.Refused,
                        $"Refusing to remove {path}: it is one of the card's main folders. Name what is inside it.");

                if (!namedFolders.Contains(path)) namedFolders.Add(path);
                await WalkAsync(reader, path, listings, folders, files, ct);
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
    private static async Task<(DevicePath Path, FileEntry Entry)> ResolveAsync(
        ICardReader reader, DevicePath wanted, Dictionary<DevicePath, Listing?> listings, CancellationToken ct)
    {
        var path = DevicePath.Of(wanted.Root);
        FileEntry? entry = null;
        foreach (var name in wanted.Relative.Split('/'))
        {
            if (entry is { IsLink: true })
                throw new AnbernicException(ErrorKind.Refused,
                    $"{path} is a link, so what is behind it is not removed through it.");

            var items = (await ListAsync(reader, path, listings, ct))?.Items ?? [];
            entry = items.FirstOrDefault(item => item.Name == name)
                ?? items.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new AnbernicException(ErrorKind.NotFound, $"There is no {wanted} on the handheld.");
            path = path.Combine(entry.Name);
        }

        return (path, entry!);
    }

    private static async Task WalkAsync(
        ICardReader reader, DevicePath folder, Dictionary<DevicePath, Listing?> listings,
        HashSet<DevicePath> folders, Dictionary<DevicePath, Item> files, CancellationToken ct)
    {
        folders.Add(folder);
        if (await ListAsync(reader, folder, listings, ct) is not { } listing) return;

        foreach (var entry in listing.Items)
        {
            var path = folder.Combine(entry.Name);
            // A link is removed itself and never followed.
            if (entry.IsDirectory && !entry.IsLink) await WalkAsync(reader, path, listings, folders, files, ct);
            else files[path] = new Item(path, entry.IsLink, entry.Bytes, entry.Modified);
        }
    }

    private static async Task<Listing?> ListAsync(
        ICardReader reader, DevicePath folder, Dictionary<DevicePath, Listing?> listings, CancellationToken ct)
    {
        if (!listings.TryGetValue(folder, out var listing))
            listings[folder] = listing = await reader.BrowseAsync(folder, ct);
        return listing;
    }

    private static string Count(int count, string thing) => $"{count} {thing}{(count == 1 ? "" : "s")}";

    private static AnbernicException Changed(string card) => new(ErrorKind.Refused,
        $"What was to be removed from {card} has changed since the removal was planned. Plan it again.");
}
