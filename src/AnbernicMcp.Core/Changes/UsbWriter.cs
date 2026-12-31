using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;
using AnbernicMcp.Usb;

namespace AnbernicMcp.Changes;

/// <summary>
/// Writes files to the cards over the USB cable, which needs neither Wi-Fi nor a code. Everything is looked at over
/// the cable first. The dashboard, when it answers, is asked for a second opinion, because it shows what the cable
/// does not.
/// </summary>
/// <remarks>
/// USB cannot move a file between folders, so each file is sent next to where it belongs under a part name and
/// renamed once all have arrived. A file it replaces is renamed aside and removed only when the new one has its name:
/// whatever stops the change, both stay whole on the card. The handheld can refuse a rename without saying, and
/// report one it made as failed, so after each it is looked at where the file is.
/// </remarks>
public sealed class UsbWriter(IUsbCards cards, WifiCheck wifi, DashboardClient client, BackupStore backups)
    : IChangeWriter
{
    private const string Staging = "MUOS/anbernic-staging";
    // Deleting one half-copied file has taken 146 seconds.
    private static readonly TimeSpan CleanUpTime = TimeSpan.FromMinutes(5);

    private readonly DashboardReader _dashboard = new(client);
    // Never disposed: that would close the connection, which is the writer's to close.
    private readonly UsbReader _usb =
        new(_ => Task.FromResult<IUsbCards?>(cards), new DashboardReader(client), wifi);

    private readonly List<DevicePath> _leftovers = [];

    private enum Renamed
    {
        Done,
        Not,
        Unknown,
    }

    /// <param name="Why">What stopped a file from being given its name.</param>
    /// <param name="Left">What to say of the card, or null when it is as it was.</param>
    private sealed record Stopped(AnbernicException Why, string? Left);

    public Task EnsureReadyAsync(CancellationToken ct) => Task.CompletedTask;

    public bool WifiMissed { get; private set; }

    public IReadOnlyList<DevicePath> Leftovers => _leftovers;

    public async Task CreateFolderAsync(DevicePath folder, CancellationToken ct)
    {
        EnsureReachable(folder);
        var made = new List<DevicePath>();
        try
        {
            await MakeAsync(folder, made, ct);
            if (await ListedAsync(folder, ct) is not { IsDirectory: true }) throw DeviceWriter.NotCreated(folder);
        }
        catch (AnbernicException e) when (e.CableUnanswered)
        {
            // A call with no answer may still be made.
            throw new AnbernicException(e.Kind, $"{e.Message} It is not known whether {folder} was created.", e)
            {
                CableUnanswered = true,
            };
        }
        catch (Exception e) when (e is AnbernicException or IOException or UnauthorizedAccessException)
        {
            await TryUndoAsync([], made);
            throw DeviceWriter.Untouched(e);
        }
        catch (OperationCanceledException)
        {
            await TryUndoAsync([], made);
            throw;
        }
    }

    public async Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken ct)
    {
        EnsureReachable(file);
        var folder = file.Parent!;
        var changeId = RandomNumberGenerator.GetHexString(12, lowercase: true);
        var part = folder.Combine(PartFile.Name(changeId, 0));
        var made = new List<DevicePath>();
        var parts = new List<DevicePath>();
        DevicePath? old = null;
        string? copies = null;
        try
        {
            old = await FindFileAsync(file, ct);
            if (old is not null) await backups.KeepAsync(_usb, old, copies = backups.NewReplacedFolder(), ct);

            await RemovePartsInAsync(folder, ct);
            await MakeAsync(folder, made, ct);
            // Listed before it is sent: a send that fails leaves some of it behind.
            parts.Add(part);
            using (var stream = new MemoryStream(content))
                await cards.SendAsync(part, stream, content.Length, null, ct);

            // The whole contents, not only the size: an edit can keep the size, and the old file goes next.
            var sent = SHA256.HashData(content);
            if (!(await _usb.Sha256Async(part, ct)).SequenceEqual(sent) ||
                !await AgreesAsync(async limit =>
                    await _dashboard.FindAsync(part, limit) is not null &&
                    (await _dashboard.Sha256Async(part, limit)).SequenceEqual(sent), ct))
                throw new AnbernicException(ErrorKind.Refused,
                    $"{file.Name} did not arrive over USB as it was sent.");
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception e) when (e is AnbernicException or IOException or UnauthorizedAccessException)
        {
            await TryUndoAsync(parts, made);
            throw DeviceWriter.Untouched(e);
        }
        catch (OperationCanceledException)
        {
            await TryUndoAsync(parts, made);
            throw;
        }

        // Giving up now would leave the change half made.
        var stopped = old is null
            ? await PlaceAsync(part, file)
            : await SwapAsync(old, part, old.Name, PartFile.Aside(old, changeId, 0));
        if (stopped is null) return;

        if (stopped.Left is null)
        {
            await TryUndoAsync(parts, made);
            throw DeviceWriter.Untouched(stopped.Why);
        }

        var kept = old is null ? "" : $" A copy of the old file is on this PC in {copies}.";
        throw new AnbernicException(stopped.Why.Kind,
            $"The edit stopped part way. {stopped.Why.Message} {stopped.Left}{kept}", stopped.Why);
    }

    public async Task RemoveFilesAsync(
        IReadOnlyList<DevicePath> files, Action<DevicePath> deleted, ICollection<DevicePath> removed,
        CancellationToken ct)
    {
        foreach (var file in files) EnsureRemovable(file);

        var asked = new List<DevicePath>();
        AnbernicException? failed = null;
        foreach (var file in files)
        {
            try
            {
                if (PartFile.Is(file.Name)) await RemovePartAsync(file, ct);
                else await cards.DeleteFileAsync(file, ct);
            }
            catch (AnbernicException e)
            {
                failed = !e.CableUnanswered
                    ? e
                    : new AnbernicException(e.Kind, $"{e.Message} It is not known whether {file} was removed.", e)
                    {
                        CableUnanswered = true,
                    };
                break;
            }

            asked.Add(file);
            deleted(file);
        }

        var stayed = await StayedAsync(asked, ct);
        foreach (var file in asked.Except(stayed)) removed.Add(file);
        if (failed is not null) ExceptionDispatchInfo.Throw(failed);
        if (stayed.Count > 0) throw StillOnTheHandheld(stayed);
    }

    public async Task<bool> RemoveEmptyFolderAsync(DevicePath folder, CancellationToken ct)
    {
        EnsureRemovable(folder);
        if (folder.IsMainFolder)
            throw new AnbernicException(ErrorKind.Refused,
                $"Refusing to remove {folder}: it is one of the card's main folders.");

        var listed = await cards.ListAsync(folder, ct);
        if (listed is { Count: > 0 } ||
            !await AgreesAsync(
                async limit => (await _dashboard.BrowseAsync(folder, limit))?.Items.Count is null or 0, ct))
            return false;

        if (listed is not null) await cards.DeleteEmptyFolderAsync(folder, ct);
        // "Not there" means gone only while the card itself still is.
        else if (cards.Capacity(folder.Root) is null ||
                 await cards.ListAsync(DevicePath.Of(folder.Root), ct) is null)
            throw new AnbernicException(ErrorKind.NotFound,
                $"The storage {folder.Root} is not available on the handheld.");

        await EnsureGoneAsync(folder, ct);
        return true;
    }

    public ValueTask DisposeAsync() => cards.DisposeAsync();

    public async Task StagedAsync(
        string changeId, IReadOnlyList<WriteItem> items, Func<CancellationToken, Task> beforeMoving,
        IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        foreach (var item in items) EnsureReachable(item.Destination);

        var parts = new List<DevicePath>();
        var made = new List<DevicePath>();
        var existing = new DevicePath?[items.Count];
        string? copies = null;
        try
        {
            await RemoveLeftoversAsync(items, ct);
            foreach (var folder in items.Select(item => item.Destination.Parent!).Distinct())
                await MakeAsync(folder, made, ct);
            await SendAsync(changeId, items, parts, progress, ct);

            for (var index = 0; index < items.Count; index++)
            {
                var destination = items[index].Destination;
                if (await FindFileAsync(destination, ct) is not { } old) continue;

                existing[index] = old;
                await backups.KeepAsync(_usb, old, copies ??= backups.NewReplacedFolder(), ct);
            }

            await beforeMoving(ct);
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception e) when (e is AnbernicException or IOException or UnauthorizedAccessException)
        {
            await TryUndoAsync(parts, made);
            throw DeviceWriter.Untouched(e);
        }
        catch (OperationCanceledException)
        {
            await TryUndoAsync(parts, made);
            throw;
        }

        // Giving up now would leave old and new files mixed.
        await NameAsync(changeId, items, parts, existing, copies);
    }

    private static void EnsureReachable(DevicePath path)
    {
        if (path.Root is not ("mmc" or "sdcard"))
            throw new AnbernicException(ErrorKind.Refused,
                $"Refusing to write {path} over USB: the cable reaches only the cards.");
        path.EnsureWritable();
    }

    // What the dashboard's removals refuse, in their words, and what the cable cannot reach.
    private static void EnsureRemovable(DevicePath path)
    {
        var why =
            !path.IsCard || path.Relative.Length == 0 ? "only what is on a card is removed." :
            path.Root is not ("mmc" or "sdcard") ? "the cable reaches only the cards." :
            null;

        if (why is not null) throw new AnbernicException(ErrorKind.Refused, $"Refusing to remove {path}: {why}");
    }

    // What a copy that was cut off left: the dashboard route's staging folder, and part files.
    private async Task RemoveLeftoversAsync(IReadOnlyList<WriteItem> items, CancellationToken ct)
    {
        foreach (var card in items.Select(item => item.Destination.Root).Distinct())
            await cards.DeleteStagingAsync(DevicePath.Of(card, Staging), ct);

        foreach (var folder in items.Select(item => item.Destination.Parent!).Distinct())
            await RemovePartsInAsync(folder, ct);
    }

    // The cable lists the whole part files. The dashboard, when it answers, shows the half ones too.
    private async Task RemovePartsInAsync(DevicePath folder, CancellationToken ct)
    {
        var listed = (await cards.ListAsync(folder, ct) ?? [])
            .Where(entry => !entry.IsDirectory && PartFile.Is(entry.Name))
            .Select(entry => entry.Name)
            .ToList();
        IReadOnlyList<string> shown = [];
        await AskAsync(async limit =>
        {
            shown = [.. (await DeviceWriter.PartFilesAsync(_dashboard, folder, limit)).Select(part => part.Name)];
            return null;
        }, ct);

        foreach (var name in listed.Union(shown)) await RemovePartAsync(folder.Combine(name), ct);
    }

    // A send stopped part way leaves a half file that the card holds and USB does not see: it can be neither
    // listed nor deleted until something is sent over its name. So that is done whether or not anything lists it,
    // for without Wi-Fi nothing may.
    private async Task RemovePartAsync(DevicePath part, CancellationToken ct)
    {
        await cards.DeleteFileAsync(part, ct);
        using var one = new MemoryStream(new byte[1]);
        await cards.SendAsync(part, one, 1, null, ct);
        await cards.DeleteFileAsync(part, ct);
    }

    private async Task MakeAsync(DevicePath folder, List<DevicePath> made, CancellationToken ct)
    {
        if (folder.Relative.Length == 0 || await cards.ListAsync(folder, ct) is not null) return;

        await MakeAsync(folder.Parent!, made, ct);
        await cards.CreateFolderAsync(folder, ct);
        made.Add(folder);
    }

    private async Task SendAsync(
        string changeId, IReadOnlyList<WriteItem> items, List<DevicePath> parts,
        IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var total = items.Sum(item => item.Bytes);
        var meter = new DeviceWriter.Meter(progress, total);
        long before = 0;
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var message =
                $"Copying {item.Destination.Name} over USB, do not unplug ({index + 1} of {items.Count})";
            var offset = before;
            var part = item.Destination.Parent!.Combine(PartFile.Name(changeId, index));
            // Listed before it is sent: a send that fails leaves some of it behind.
            parts.Add(part);
            await using (var content = item.Open())
                await cards.SendAsync(part, content, item.Bytes,
                    new DeviceWriter.Forward(sent => meter.Report(offset + sent, message)), ct);
            before += item.Bytes;
            meter.Report(before, message);

            if ((await _usb.FindAsync(part, ct))?.Bytes != item.Bytes ||
                !await AgreesAsync(
                    async limit => (await _dashboard.FindAsync(part, limit))?.Bytes == item.Bytes, ct))
                throw new AnbernicException(ErrorKind.Unavailable,
                    $"{item.Destination.Name} did not arrive whole over USB.");
        }
    }

    private async Task NameAsync(
        string changeId, IReadOnlyList<WriteItem> items, IReadOnlyList<DevicePath> parts,
        IReadOnlyList<DevicePath?> existing, string? copies)
    {
        // Data first, then the files that name it, so that the menu never shows a game that is not all there.
        var order = Enumerable.Range(0, items.Count).OrderBy(index => items[index].Stage).ToList();
        var named = new List<DevicePath>();
        foreach (var index in order)
        {
            var destination = items[index].Destination;
            var old = existing[index];
            var stopped = old is null
                ? await PlaceAsync(parts[index], destination)
                : await SwapAsync(old, parts[index], destination.Name, PartFile.Aside(old, changeId, index));
            if (stopped is null)
            {
                named.Add(destination);
                continue;
            }

            var left = order.Skip(named.Count).Select(each => items[each].Destination);
            var said = stopped.Left is null ? "" :
                old is null ? $"{stopped.Left} " : $"{stopped.Left} A copy of it is on this PC in {copies}. ";
            throw new AnbernicException(stopped.Why.Kind,
                $"The copy stopped part way through. {stopped.Why.Message} " +
                $"In place: {(named.Count == 0 ? "nothing" : string.Join(", ", named))}. " +
                $"Not in place: {string.Join(", ", left)}. " +
                said + "Plan it again; files that arrived are skipped.", stopped.Why);
        }
    }

    // A file under the name it has on the card, which may differ in letter case, or null. A folder is refused:
    // renaming would move a whole one out of the way as readily as a file.
    private async Task<DevicePath?> FindFileAsync(DevicePath file, CancellationToken ct)
    {
        if (await ListedAsync(file, ct) is not { } there) return null;
        if (there.IsDirectory) throw new AnbernicException(ErrorKind.Refused, $"{file} is a folder.");

        return file.Parent!.Combine(there.Name);
    }

    // Gives an arrived file a name that no file has yet.
    private async Task<Stopped?> PlaceAsync(DevicePath part, DevicePath file)
    {
        try
        {
            await EnsureFreeAsync(file, CancellationToken.None);
        }
        catch (AnbernicException e)
        {
            return new Stopped(e, null);
        }

        var (named, why) = await RenameAsync(part, file.Name);
        return named switch
        {
            Renamed.Done => null,
            Renamed.Not => new Stopped(why!, null),
            _ => new Stopped(why!, $"It could not be told whether {file} was written."),
        };
    }

    // The old file is moved out of the way rather than removed, so that a whole one is on the card until the new one
    // has its name.
    private async Task<Stopped?> SwapAsync(DevicePath old, DevicePath part, string name, DevicePath aside)
    {
        var (moved, why) = await RenameAsync(old, aside.Name);
        if (moved == Renamed.Not) return new Stopped(why!, null);
        if (moved == Renamed.Unknown)
            return new Stopped(why!,
                $"It could not be told whether {old} was moved: if it is not there, it is on the card as {aside.Name}.");

        var (named, then) = await RenameAsync(part, name);
        if (named == Renamed.Done)
        {
            await RemoveAsideAsync(aside);
            return null;
        }

        if (named == Renamed.Unknown)
            return new Stopped(then!,
                $"It could not be told whether {old} was replaced. If it is not there, it is on the card as " +
                $"{aside.Name}.");

        var (back, _) = await RenameAsync(aside, old.Name);
        return new Stopped(then!, back == Renamed.Done
            ? null
            : $"{old} is not in its place: on the card the old file is {aside.Name} and the new one {part.Name}.");
    }

    // The handheld can refuse a rename without a word, or make it and report a failure: only looking tells.
    private async Task<(Renamed Outcome, AnbernicException? Why)> RenameAsync(DevicePath item, string newName)
    {
        AnbernicException? failed = null;
        try
        {
            await cards.RenameAsync(item, newName, CancellationToken.None);
        }
        catch (AnbernicException e)
        {
            // A call with no answer may still be made, so nothing seen now can be counted on.
            if (e.CableUnanswered) return (Renamed.Unknown, e);
            failed = e;
        }

        var there = await StillThereAsync(item.Parent!.Combine(newName), CancellationToken.None);
        var still = await StillThereAsync(item, CancellationToken.None);
        if (there == true && still == false) return (Renamed.Done, null);

        failed ??= new AnbernicException(ErrorKind.Unavailable, $"The handheld did not rename {item} to {newName}.");
        return (there == false && still == true ? Renamed.Not : Renamed.Unknown, failed);
    }

    // The new file is in place, so an old copy that stays behind is only to be told about.
    private async Task RemoveAsideAsync(DevicePath aside)
    {
        try
        {
            await cards.DeleteFileAsync(aside, CancellationToken.None);
            if (await ListedAsync(aside, CancellationToken.None) is null) return;
        }
        catch (AnbernicException)
        {
            // It is told about, as one that stayed.
        }

        _leftovers.Add(aside);
    }

    // Renaming onto a name that exists overwrites it without a word and leaves a ghost, so it is never asked for.
    private async Task EnsureFreeAsync(DevicePath destination, CancellationToken ct)
    {
        var entries = await cards.ListAsync(destination.Parent!, ct) ?? [];
        if (entries.Any(entry => entry.Name.Equals(destination.Name, StringComparison.OrdinalIgnoreCase)) ||
            !await AgreesAsync(async limit => await _dashboard.FindAsync(destination, limit) is null, ct))
            throw new AnbernicException(ErrorKind.Refused, $"{destination} is already on the handheld.");
    }

    // What the cable does not see it "deletes" without a word.
    private async Task EnsureGoneAsync(DevicePath path, CancellationToken ct)
    {
        if (await StillThereAsync(path, ct) == true) throw StillOnTheHandheld([path]);
    }

    private static AnbernicException StillOnTheHandheld(IReadOnlyList<DevicePath> paths) => new(ErrorKind.Unavailable,
        $"{string.Join(", ", paths)} {(paths.Count == 1 ? "is" : "are")} still on the handheld: " +
        "it could not be removed over USB.");

    // Those of one folder that are seen to be there still: one listing, and one question for the rest.
    private async Task<IReadOnlyList<DevicePath>> StayedAsync(IReadOnlyList<DevicePath> paths, CancellationToken ct)
    {
        if (paths.Count == 0) return [];

        var folder = paths[0].Parent!;
        var stayed = new List<DevicePath>();
        try
        {
            var listed = await cards.ListAsync(folder, ct) ?? [];
            stayed.AddRange(paths.Where(path => Named(listed, path.Name) is not null));
        }
        catch (AnbernicException)
        {
            // The cable is out: only the dashboard can say.
        }

        var unseen = paths.Except(stayed).ToList();
        if (unseen.Count == 0) return stayed;

        await AskAsync(async limit =>
        {
            var listing = await _dashboard.BrowseAsync(folder, limit);
            stayed.AddRange(unseen.Where(path => listing?.Find(path) is not null));
            return null;
        }, ct);
        return stayed;
    }

    // Whether something is there, and under which name, is told by a listing without asking about each item.
    private async Task<UsbEntry?> ListedAsync(DevicePath path, CancellationToken ct) =>
        await cards.ListAsync(path.Parent!, ct) is { } listed ? Named(listed, path.Name) : null;

    private static UsbEntry? Named(IReadOnlyList<UsbEntry> listed, string name) =>
        listed.FirstOrDefault(entry => entry.Name == name)
        ?? listed.FirstOrDefault(entry => entry.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Null when neither the cable nor the dashboard can say.</summary>
    private async Task<bool?> StillThereAsync(DevicePath path, CancellationToken ct)
    {
        bool? listed = null;
        try
        {
            listed = await ListedAsync(path, ct) is not null;
        }
        catch (AnbernicException)
        {
            // The cable is out: only the dashboard can say.
        }

        if (listed == true) return true;

        var answer = await AskAsync(
            async limit => await _dashboard.FindAsync(path, limit) is null ? null : "It is there.", ct);
        return answer.No is not null ? true : answer.Asked ? false : listed;
    }

    /// <summary>Whether the dashboard has nothing against what the cable showed. Silence is not against it.</summary>
    private async Task<bool> AgreesAsync(Func<CancellationToken, Task<bool>> holds, CancellationToken ct) =>
        (await AskAsync(async limit => await holds(limit) ? null : "It does not.", ct)).No is null;

    private async Task<Answer> AskAsync(Func<CancellationToken, Task<string?>> question, CancellationToken ct)
    {
        var answer = await wifi.AskAsync(question, ct);
        WifiMissed |= !answer.Asked;
        return answer;
    }

    private async Task TryUndoAsync(IReadOnlyList<DevicePath> parts, IReadOnlyList<DevicePath> made)
    {
        using var limit = new CancellationTokenSource(CleanUpTime);
        try
        {
            foreach (var part in parts) await RemovePartAsync(part, limit.Token);
            foreach (var folder in made.Reverse()) await cards.DeleteEmptyFolderAsync(folder, limit.Token);
        }
        catch (Exception e) when (e is AnbernicException or OperationCanceledException)
        {
            // Out of reach, most likely: the next copy removes the part files.
        }
    }
}
