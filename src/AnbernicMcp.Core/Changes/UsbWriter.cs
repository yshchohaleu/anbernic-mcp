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
/// renamed once all have arrived.
/// </remarks>
public sealed class UsbWriter(IUsbCards cards, WifiCheck wifi, DashboardClient client, BackupStore backups)
    : IChangeWriter
{
    private const string Staging = "MUOS/anbernic-staging";
    // Deleting one half-copied file has taken 146 seconds.
    private static readonly TimeSpan CleanUpTime = TimeSpan.FromMinutes(5);

    private readonly DashboardReader _dashboard = new(client);
    // Never disposed: that would close the connection, which is the writer's to close.
    private readonly UsbReader _usb = new(_ => Task.FromResult<IUsbCards?>(cards), new DashboardReader(client));

    public Task EnsureReadyAsync(CancellationToken ct) => Task.CompletedTask;

    public bool WifiMissed { get; private set; }

    public async Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken ct)
    {
        EnsureReachable(file);
        var folder = file.Parent!;
        var part = folder.Combine(PartFile.Name(RandomNumberGenerator.GetHexString(12, lowercase: true), 0));
        var made = new List<DevicePath>();
        var parts = new List<DevicePath>();
        DevicePath? old = null;
        string? copies = null;
        try
        {
            if (await _usb.FindAsync(file, ct) is { } there)
            {
                // Under the name it has on the card, which may differ in letter case.
                old = folder.Combine(there.Name);
                await backups.KeepAsync(_usb, old, copies = backups.NewReplacedFolder(), ct);
            }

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

        var target = old ?? file;
        try
        {
            if (old is not null) await cards.DeleteFileAsync(old, CancellationToken.None);
            await EnsureFreeAsync(target, CancellationToken.None);
            await cards.RenameAsync(part, target.Name, CancellationToken.None);
        }
        catch (AnbernicException e)
        {
            if (old is not null &&
                await StillThereAsync(old, CancellationToken.None) is var there && there != true)
                throw new AnbernicException(e.Kind,
                    (there == false
                        ? "The edit stopped after the old file was removed."
                        : "The edit stopped, and it could not be told whether the old file was removed.") +
                    $" {e.Message} The old file is on this PC in {copies}; the new one is on the card as " +
                    $"{part.Name}. Plan it again.", e);

            await TryUndoAsync(parts, made);
            throw DeviceWriter.Untouched(e);
        }
    }

    public async Task RemoveFileAsync(DevicePath file, CancellationToken ct)
    {
        EnsureRemovable(file);
        if (PartFile.Is(file.Name)) await RemovePartAsync(file, ct);
        else await cards.DeleteFileAsync(file, ct);

        await EnsureGoneAsync(file, ct);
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
        else if (await _usb.BrowseAsync(DevicePath.Of(folder.Root), ct) is null)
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
                if (await _usb.FindAsync(destination, ct) is not { } there) continue;

                // Under the name it has on the card, which may differ in letter case.
                var old = destination.Parent!.Combine(there.Name);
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
        await NameAsync(items, parts, existing, copies);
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
        var listed = (await DeviceWriter.PartFilesAsync(_usb, folder, ct)).Select(part => part.Name).ToList();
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
        IReadOnlyList<WriteItem> items, IReadOnlyList<DevicePath> parts, IReadOnlyList<DevicePath?> existing,
        string? copies)
    {
        // Data first, then the files that name it, so that the menu never shows a game that is not all there.
        var order = Enumerable.Range(0, items.Count).OrderBy(index => items[index].Stage).ToList();
        var named = new List<DevicePath>();
        DevicePath? removing = null;
        try
        {
            foreach (var index in order)
            {
                var destination = items[index].Destination;
                if (existing[index] is { } old)
                {
                    removing = old;
                    await cards.DeleteFileAsync(old, CancellationToken.None);
                }

                await EnsureFreeAsync(destination, CancellationToken.None);
                await cards.RenameAsync(parts[index], destination.Name, CancellationToken.None);
                removing = null;
                named.Add(destination);
            }
        }
        catch (AnbernicException e)
        {
            var left = order.Skip(named.Count).Select(index => items[index].Destination);
            var lost = "";
            if (removing is not null &&
                await StillThereAsync(removing, CancellationToken.None) is var there && there != true)
                lost = $"{(there == false ? "Now" : "May now be")} only on this PC, in {copies}: {removing}. ";
            throw new AnbernicException(e.Kind,
                $"The copy stopped part way through. {e.Message} " +
                $"In place: {(named.Count == 0 ? "nothing" : string.Join(", ", named))}. " +
                $"Not in place: {string.Join(", ", left)}. " +
                lost + "Plan it again; files that arrived are skipped.", e);
        }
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
        if (await StillThereAsync(path, ct) == true)
            throw new AnbernicException(ErrorKind.Unavailable,
                $"{path} is still on the handheld: it could not be removed over USB.");
    }

    /// <summary>Null when neither the cable nor the dashboard can say.</summary>
    private async Task<bool?> StillThereAsync(DevicePath path, CancellationToken ct)
    {
        bool? listed = null;
        try
        {
            listed = await _usb.FindAsync(path, ct) is not null;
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
