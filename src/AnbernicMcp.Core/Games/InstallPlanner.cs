using System.Security.Cryptography;
using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Games;

public enum CopyAction { New, Skip, Replace }

public enum CopyStage { Data, Index, Playlist }

/// <summary>One file of an install. It comes from a file on the PC, or else from <paramref name="Content"/>.</summary>
public sealed record CopyItem(
    DevicePath Destination, long Bytes, CopyAction Action, CopyStage Stage,
    string? SourceFile, byte[]? Content, DateTimeOffset SourceModified);

public sealed record InstallRequest(
    string System, string Title, IReadOnlyList<string> Files, string? Card, string? Folder, bool Overwrite,
    IReadOnlyList<string> BiosFiles);

/// <summary>Plans putting a game on the handheld: what goes where, shown before anything is copied.</summary>
public sealed class InstallPlanner(
    ICardReaders readers, CardLayout layout, Catalogues catalogues, BiosInspector inspector, DeviceWriter writer,
    PendingChanges changes)
{
    private const int MaxTitle = 100;
    private const int MaxSummary = 200;

    private sealed record Folder(DevicePath Path, int Files);

    /// <summary>A file wanted on the handheld, and what is at its place now.</summary>
    private sealed record Wanted(DevicePath Destination, CopyStage Stage, string? Source, byte[]? Content, bool Bios)
    {
        public long Bytes { get; init; }
        public DateTimeOffset Modified { get; init; }
        public FileEntry? There { get; init; }
        public CopyAction Action { get; init; }
        public bool Unchecked { get; init; }
        public string? Warning { get; init; }
    }

    public async Task<PlannedChange> PlanAsync(InstallRequest request, CancellationToken ct)
    {
        CheckName(request.Title, "title");
        if (request.Title.Length > MaxTitle)
            throw Invalid($"The title is over {MaxTitle} characters. Shorten it.");

        await using var reader = await readers.OpenAsync(ct);
        var cores = await catalogues.CoresAsync(reader.OverUsb, ct);
        var system = cores.Find(request.System) ?? throw Invalid(
            $"The handheld has no system called '{request.System}'. It knows: " +
            string.Join(", ", cores.Systems.Select(known => known.Name)) + ".");

        var sources = Sources(request.Files, out var discs);
        var folder = await FolderAsync(reader, system, cores, request.Card, request.Folder, ct);

        var wanted = new List<Wanted>();
        foreach (var source in sources)
        {
            var name = source.Name;
            CheckName(name, "file name");
            var stage = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".cue" or ".gdi" => CopyStage.Index,
                ".m3u" => CopyStage.Playlist,
                _ => CopyStage.Data,
            };
            wanted.Add(new Wanted(folder.Combine(name), stage, source.Path, null, Bios: false));
        }

        if (DiscSet.Playlist([.. discs.Select(Path.GetFileName)!]) is { } playlist)
            wanted.Add(new Wanted(folder.Combine(request.Title + ".m3u"), CopyStage.Playlist,
                null, Encoding.UTF8.GetBytes(playlist), Bios: false));

        wanted.AddRange(await BiosAsync(reader, system, request.BiosFiles, ct));
        CheckNamesDiffer(wanted);

        var listings = new Dictionary<string, Listing?>();
        for (var i = 0; i < wanted.Count; i++)
            wanted[i] = await CompareAsync(reader, wanted[i], request.Overwrite, listings, ct);

        var copied = wanted.Where(file => file.Action != CopyAction.Skip).ToList();
        if (copied.Count == 0)
            throw new AnbernicException(ErrorKind.Refused,
                $"{request.Title} is already on the handheld in {folder}: there is nothing to copy." +
                (wanted.Any(file => file.Unchecked)
                    ? " Files of the same size were not compared; pass overwrite to compare their contents and " +
                      "replace any that differ."
                    : ""));

        var replaced = copied.Where(file => file.Action == CopyAction.Replace).ToList();
        if (replaced.Count > 0 && !request.Overwrite)
            throw new AnbernicException(ErrorKind.Refused,
                "Already on the handheld and different: " +
                string.Join(", ", replaced.Select(file => file.Destination.ToString())) +
                ". Pass overwrite to replace them; the old copies are kept on the PC.");

        await CheckRoomAsync(reader, copied, ct);

        var items = wanted.Select(file => new CopyItem(
            file.Destination, file.Bytes, file.Action, file.Stage, file.Source, file.Content, file.Modified)).ToList();

        return await changes.AddAsync(
            Summary(request.Title, folder, copied),
            await DetailsAsync(reader, system, wanted, discs, ct),
            [.. copied.Select(file => file.Destination)],
            reader.OverUsb,
            verify: async (context, token) =>
            {
                CheckSources(wanted);
                await CheckDestinationsAsync(context.Reader, wanted, token);
            },
            apply: async (context, token) =>
            {
                await context.Writer.StagedAsync(context.ChangeId, [.. items.Where(item => item.Action != CopyAction.Skip)
                    .Select(item => new WriteItem(item.Destination, item.Bytes, item.Stage, () => Open(item)))],
                    // A game may be playing: only what is about to be overwritten is looked at again.
                    again => CheckDestinationsAsync(context.Reader, wanted, again), context.Progress, token);
                return Report(request.Title, items);
            },
            ct: ct);
    }

    private static Stream Open(CopyItem item) =>
        item.SourceFile is null ? new MemoryStream(item.Content!) : File.OpenRead(item.SourceFile);

    private static string Report(string title, IReadOnlyList<CopyItem> items)
    {
        var written = items.Where(item => item.Action != CopyAction.Skip).Select(item => item.Destination.ToString());
        var skipped = items.Where(item => item.Action == CopyAction.Skip).Select(item => item.Destination.ToString())
            .ToList();
        return $"Installed {title}. Written: {string.Join(", ", written)}." +
               (skipped.Count == 0 ? "" : $" Already there: {string.Join(", ", skipped)}.");
    }

    /// <summary>The given files with their tracks, and which of them are discs.</summary>
    private static List<GameFile> Sources(IReadOnlyList<string> files, out List<string> discs)
    {
        if (files.Count == 0) throw Invalid("Give at least one file.");

        var given = new List<string>();
        // Each track, with the name its cue or gdi calls it by.
        var tracks = new Dictionary<string, string>(PcPaths.Comparer);
        var all = new List<string>();
        foreach (var file in files.Select(FullPath))
        {
            if (!File.Exists(file) || !Real(file).Exists)
                throw new AnbernicException(ErrorKind.NotFound, $"There is no file {file} on this PC.");
            given.Add(file);
            all.Add(file);
            foreach (var track in DiscSet.TrackFiles(file))
            {
                tracks.TryAdd(track.Path, track.Name);
                all.Add(track.Path);
            }
        }

        // A track given next to its cue is part of that disc, not a disc of its own. A playlist given with
        // the files is used as it is.
        discs = given.Any(file => Path.GetExtension(file).Equals(".m3u", StringComparison.OrdinalIgnoreCase))
            ? []
            : [.. DiscSet.Discs([.. given.Where(file => !tracks.ContainsKey(file))
                .Distinct(PcPaths.Comparer)])];
        return [.. all.Distinct(PcPaths.Comparer)
            .Select(file => new GameFile(file, tracks.GetValueOrDefault(file) ?? Path.GetFileName(file)))];
    }

    private static string FullPath(string file) => Path.IsPathFullyQualified(file)
        ? Path.GetFullPath(file)
        : throw Invalid($"Give the full path of '{file}'.");

    /// <summary>
    /// The file that is read: where the path is a link, what it points to. A link's own size is not the file's.
    /// </summary>
    private static FileInfo Real(string file)
    {
        var info = new FileInfo(file);
        return info.LinkTarget is null ? info : (FileInfo)info.ResolveLinkTarget(returnFinalTarget: true)!;
    }

    /// <summary>The folder for this system: the card where it already has the most files wins.</summary>
    private async Task<DevicePath> FolderAsync(
        ICardReader reader, SystemInfo system, CoreCatalogue cores, string? card, string? folder, CancellationToken ct)
    {
        var cards = await layout.GetCardsAsync(reader, ct);
        if (card is not null && !cards.Contains(card))
            throw new AnbernicException(ErrorKind.NotFound,
                $"There is no card '{card}'. The handheld has: {string.Join(", ", cards)}.");

        var assign = await catalogues.AssignAsync(reader, ct);
        bool Belongs(string name) => assign.SystemFor(name) is { } mapped && cores.Find(mapped)?.Name == system.Name;

        if (folder is not null && !Belongs(folder))
            throw Invalid($"The handheld does not treat a folder '{folder}' as {system.Name}. " +
                          $"Accepted names: {Accepted(assign, system, cores)}.");

        // SD2 first, so that it wins when nothing else decides.
        var preferred = card is not null ? [card] : cards.Reverse().ToList();
        var found = new List<Folder>();
        foreach (var candidate in preferred)
        {
            if (await reader.BrowseAsync(DevicePath.Of(candidate, "ROMS"), ct) is not { } roms) continue;

            var names = roms.Items.Where(item => item.IsDirectory &&
                (folder is null ? Belongs(item.Name) : item.Name.Equals(folder, StringComparison.OrdinalIgnoreCase)));
            foreach (var item in names)
            {
                var path = DevicePath.Of(candidate, $"ROMS/{item.Name}");
                found.Add(new Folder(path, (await reader.BrowseAsync(path, ct))?.Items.Count ?? 0));
            }
        }

        if (found.Count > 0) return found.MaxBy(candidate => candidate.Files)!.Path;
        if (folder is not null) return DevicePath.Of(preferred[0], $"ROMS/{folder}");

        throw Invalid($"No ROMS folder for {system.Name} exists yet. Pass folder as one of: " +
                      $"{Accepted(assign, system, cores)}.");
    }

    private static string Accepted(AssignMap assign, SystemInfo system, CoreCatalogue cores) => string.Join(", ",
        assign.Folders.Where(name => cores.Find(assign.SystemFor(name)!)?.Name == system.Name)
            .Order(StringComparer.Ordinal));

    private async Task<IReadOnlyList<Wanted>> BiosAsync(
        ICardReader reader, SystemInfo system, IReadOnlyList<string> files, CancellationToken ct)
    {
        if (files.Count == 0) return [];

        var folder = await layout.LocateAsync(reader, "bios", ct);
        var wanted = new List<Wanted>();
        foreach (var source in files.Select(FullPath))
        {
            if (!File.Exists(source))
                throw new AnbernicException(ErrorKind.NotFound, $"There is no file {source} on this PC.");

            var hash = await HashAsync(source, ct);
            var byContent = system.Bios.FirstOrDefault(
                bios => hash.Equals(bios.Md5, StringComparison.OrdinalIgnoreCase));
            var listed = byContent
                ?? system.Bios.FirstOrDefault(bios => Path.GetFileName(bios.File)
                    .Equals(Path.GetFileName(source), StringComparison.OrdinalIgnoreCase))
                ?? throw Invalid($"{source} is not a BIOS file the handheld lists for {system.Name}: " +
                                 "neither its contents nor its name match.");

            wanted.Add(new Wanted(folder.Combine(listed.File), CopyStage.Data, source, null, Bios: true)
            {
                Warning = byContent is null && !string.IsNullOrEmpty(listed.Md5)
                    ? $"warning: {Path.GetFileName(source)} has the name of {listed.File} but not its contents; " +
                      "the handheld may not accept it."
                    : null,
            });
        }

        return wanted;
    }

    private static async Task<string> HashAsync(string file, CancellationToken ct)
    {
        await using var content = File.OpenRead(file);
        return Convert.ToHexStringLower(await MD5.HashDataAsync(content, ct));
    }

    private static void CheckNamesDiffer(IEnumerable<Wanted> wanted)
    {
        var clash = wanted.GroupBy(file => file.Destination.ToString(), StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (clash is not null)
            throw Invalid($"Two files would have the same name, {clash.Key}: " +
                          string.Join(" and ", clash.Select(file => file.Source ?? "the playlist")) + ".");
    }

    /// <summary>Fills in the size of a wanted file and what has to be done about the one already there.</summary>
    private static async Task<Wanted> CompareAsync(
        ICardReader reader, Wanted file, bool overwrite, Dictionary<string, Listing?> listings, CancellationToken ct)
    {
        var info = file.Source is null ? null : Real(file.Source);
        var bytes = info?.Length ?? file.Content!.Length;

        var parent = file.Destination.Parent!;
        if (!listings.TryGetValue(parent.ToString(), out var listing))
            listings[parent.ToString()] = listing = await reader.BrowseAsync(parent, ct);
        var there = listing?.Items.FirstOrDefault(item =>
            item.Name.Equals(file.Destination.Name, StringComparison.OrdinalIgnoreCase));

        var destination = there is null ? file.Destination : parent.Combine(there.Name);
        if (there is { IsDirectory: true }) throw Invalid($"{destination} is a folder.");

        var action = there is null ? CopyAction.New : CopyAction.Replace;
        var compared = false;
        if (there is not null && there.Bytes == bytes)
        {
            // Discs are told apart by size. A cue, a playlist or a BIOS of the right size can still be the wrong
            // one, and so can anything the person has asked to overwrite.
            compared = overwrite || file.Bios || file.Stage != CopyStage.Data;
            if (!compared || await SameContentAsync(reader, file, destination, ct)) action = CopyAction.Skip;
        }

        return file with
        {
            Destination = destination,
            Bytes = bytes,
            Modified = info is null ? default : new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero),
            There = there,
            Action = action,
            Unchecked = action == CopyAction.Skip && !compared,
        };
    }

    private static async Task<bool> SameContentAsync(
        ICardReader reader, Wanted file, DevicePath there, CancellationToken ct)
    {
        byte[] expected;
        if (file.Content is not null) expected = SHA256.HashData(file.Content);
        else
        {
            await using var source = File.OpenRead(file.Source!);
            expected = await SHA256.HashDataAsync(source, ct);
        }

        var actual = await reader.Sha256Async(there, ct);
        return actual.AsSpan().SequenceEqual(expected);
    }

    private async Task CheckRoomAsync(ICardReader reader, IReadOnlyList<Wanted> copied, CancellationToken ct)
    {
        foreach (var card in copied.GroupBy(file => file.Destination.Root))
        {
            var needed = card.Sum(file => file.Bytes);
            var free = (await reader.BrowseAsync(DevicePath.Of(card.Key), ct))?.FreeBytes ?? 0;
            // A cut-off copy's leftovers are removed before this one writes, so their room counts.
            if (needed > free)
                free += await writer.LeftoverBytesAsync(
                    reader, card.Key, card.Select(file => file.Destination.Parent!), ct);
            if (needed > free)
                throw new AnbernicException(ErrorKind.NoSpace,
                    $"{card.Key} has {ByteSize.Format(free)} free and {ByteSize.Format(needed)} is needed.");
        }
    }

    private static void CheckSources(IReadOnlyList<Wanted> wanted)
    {
        foreach (var file in wanted.Where(file => file.Source is not null))
        {
            var info = Real(file.Source!);
            if (!info.Exists || info.Length != file.Bytes || info.LastWriteTimeUtc != file.Modified.UtcDateTime)
                throw Changed(file.Source!);
        }
    }

    private static async Task CheckDestinationsAsync(
        ICardReader reader, IReadOnlyList<Wanted> wanted, CancellationToken ct)
    {
        foreach (var file in wanted)
        {
            var now = await reader.FindAsync(file.Destination, ct);
            if (now?.Bytes != file.There?.Bytes || now?.Modified != file.There?.Modified)
                throw Changed(file.Destination.ToString());
        }
    }

    private async Task<IReadOnlyList<string>> DetailsAsync(
        ICardReader reader, SystemInfo system, IReadOnlyList<Wanted> wanted, IReadOnlyList<string> discs,
        CancellationToken ct)
    {
        var lines = wanted.Select(file => file.Action switch
        {
            CopyAction.Skip when file.Unchecked =>
                $"skip {file.Destination} (already there: same size, contents not compared)",
            CopyAction.Skip => $"skip {file.Destination} (already there)",
            CopyAction.Replace => $"replace {file.Destination} ({ByteSize.Format(file.There!.Bytes)} with {ByteSize.Format(file.Bytes)})",
            _ => $"copy {file.Destination} ({ByteSize.Format(file.Bytes)})",
        }).ToList();

        lines.AddRange(wanted.Select(file => file.Warning).OfType<string>());
        if (discs.Count > 1)
            lines.Add("playlist: " + string.Join(", ", discs.Select(Path.GetFileName)));

        // How things stand now, before any BIOS file in this plan is copied.
        lines.AddRange((await inspector.CheckAsync(reader, system, ct)).Select(bios => $"BIOS {bios.File}: {bios.State switch
        {
            BiosState.Correct => "correct",
            BiosState.WrongHash => "wrong hash",
            BiosState.Missing => "missing",
            _ => "present, no known hash",
        }}"));
        if (system.DefaultCore is not null)
            lines.Add($"The default core, {system.DefaultCore}, {(system.DefaultNeedsBios ? "needs" : "does not need")} a BIOS.");

        return lines;
    }

    private static string Summary(string title, DevicePath folder, IReadOnlyList<Wanted> copied)
    {
        var games = copied.Where(file => !file.Bios).ToList();
        var bios = copied.Count - games.Count;
        var replaced = copied.Count(file => file.Action == CopyAction.Replace);

        var rest = games.Count > 0
            ? $": {Count(games.Count, "file")} ({ByteSize.Format(games.Sum(file => file.Bytes))}) to {folder}"
            : $": nothing new in {folder}";
        if (bios > 0) rest += $", adds {Count(bios, "BIOS file")}";
        rest += replaced == 0 ? ", replaces nothing" : $", replaces {Count(replaced, "file")}";

        // The title gives way, so that what is replaced is never cut off.
        var room = MaxSummary - "Install ".Length - rest.Length;
        if (title.Length > room) title = title[..Math.Max(room - 3, 0)] + "...";
        return "Install " + title + rest;
    }

    private static string Count(int count, string thing) => $"{count} {thing}{(count == 1 ? "" : "s")}";

    /// <summary>Refuses what the card's file system cannot hold, or would hide.</summary>
    private static void CheckName(string name, string what)
    {
        if (name.Length == 0 || Encoding.UTF8.GetByteCount(name) > 255 || name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            name.Any(char.IsControl) || name.StartsWith('.') || name.EndsWith('.') || name.EndsWith(' '))
            throw Invalid($"The {what} '{PendingChanges.Clamp(name)}' cannot be used on the card. It may not be " +
                          "empty or very long, start with a dot, end with a dot or space, or contain \\ / : * ? \" < > |.");
    }

    private static AnbernicException Changed(string what) => new(ErrorKind.Refused,
        $"{what} has changed since the install was planned. Plan it again.");

    private static AnbernicException Invalid(string message) => new(ErrorKind.Invalid, message);
}
