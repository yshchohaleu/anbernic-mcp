using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Usb;

namespace AnbernicMcp.Changes;

/// <summary>
/// Writes files to the cards over the USB cable, which needs no code. The dashboard is only read: to see what
/// arrived, to find what was left behind, and to keep copies of what is replaced.
/// </summary>
/// <remarks>
/// USB cannot move a file between folders, so each file is sent next to where it belongs under a part name and
/// renamed once all have arrived.
/// </remarks>
public sealed class UsbWriter(IUsbCards cards, DashboardClient client, BackupStore backups) : IChangeWriter
{
    private const string Staging = "MUOS/anbernic-staging";
    // Deleting one half-copied file has taken 146 seconds.
    private static readonly TimeSpan CleanUpTime = TimeSpan.FromMinutes(5);

    public Task EnsureReadyAsync(CancellationToken ct) => Task.CompletedTask;

    public Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task RemoveFileAsync(DevicePath file, CancellationToken ct) => throw new NotSupportedException();

    public Task<bool> RemoveEmptyFolderAsync(DevicePath folder, CancellationToken ct) =>
        throw new NotSupportedException();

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
                if (await client.FindAsync(destination, ct) is not { } there) continue;

                // Under the name it has on the card, which may differ in letter case.
                var old = destination.Parent!.Combine(there.Name);
                existing[index] = old;
                await backups.KeepAsync(old, copies ??= backups.NewReplacedFolder(), ct);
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

    // What a copy that was cut off left: the dashboard route's staging folder, and part files. They are looked for
    // over the dashboard, because USB does not show all of them.
    private async Task RemoveLeftoversAsync(IReadOnlyList<WriteItem> items, CancellationToken ct)
    {
        foreach (var card in items.Select(item => item.Destination.Root).Distinct())
            await cards.DeleteStagingAsync(DevicePath.Of(card, Staging), ct);

        foreach (var folder in items.Select(item => item.Destination.Parent!).Distinct())
        {
            if (await client.BrowseAsync(folder, ct) is not { } listing) continue;

            foreach (var item in listing.Items.Where(
                         item => !item.IsDirectory && !item.IsLink && PartFile.Is(item.Name)))
                await RemovePartAsync(folder.Combine(item.Name), ct);
        }
    }

    // A send stopped part way leaves a half file that the card holds and USB does not see: it can be neither
    // listed nor deleted until something is sent over its name.
    private async Task RemovePartAsync(DevicePath part, CancellationToken ct)
    {
        await cards.DeleteFileAsync(part, ct);
        if (await client.FindAsync(part, ct) is null) return;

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

            if ((await client.FindAsync(part, ct))?.Bytes != item.Bytes)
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
            var gone = removing is not null && !await StillThereAsync(removing) ? removing : null;
            throw new AnbernicException(e.Kind,
                $"The copy stopped part way through. {e.Message} " +
                $"In place: {(named.Count == 0 ? "nothing" : string.Join(", ", named))}. " +
                $"Not in place: {string.Join(", ", left)}. " +
                (gone is null ? "" : $"Now only on this PC, in {copies}: {gone}. ") +
                "Plan it again; files that arrived are skipped.", e);
        }
    }

    // Renaming onto a name that exists overwrites it without a word and leaves a ghost, so it is never asked for.
    private async Task EnsureFreeAsync(DevicePath destination, CancellationToken ct)
    {
        var entries = await cards.ListAsync(destination.Parent!, ct) ?? [];
        if (entries.Any(entry => entry.Name.Equals(destination.Name, StringComparison.OrdinalIgnoreCase)))
            throw new AnbernicException(ErrorKind.Refused, $"{destination} is already on the handheld.");
    }

    private async Task<bool> StillThereAsync(DevicePath file)
    {
        try
        {
            return await client.FindAsync(file, CancellationToken.None) is not null;
        }
        catch (AnbernicException)
        {
            // Not knowing, say it is gone: the person then looks at the copy.
            return false;
        }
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
