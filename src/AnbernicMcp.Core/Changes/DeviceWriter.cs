using System.Diagnostics;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Changes;

/// <summary>One file to put on the handheld as part of a larger copy.</summary>
public sealed record WriteItem(DevicePath Destination, long Bytes, CopyStage Stage, Func<Stream> Open);

/// <summary>Writes files to the handheld, keeping a copy of whatever they replace.</summary>
public sealed class DeviceWriter(DashboardClient client, BackupStore backups) : IChangeWriter
{
    private const string Staging = "MUOS/anbernic-staging";
    private const int MaxStagedName = 100;
    private static readonly TimeSpan CleanUpTime = TimeSpan.FromSeconds(10);

    // What is written over the dashboard is looked at over it too.
    private readonly DashboardReader _dashboard = new(client);

    public bool WifiMissed => false;

    // The dashboard moves a file over the old one in one step, so none is ever left aside.
    public IReadOnlyList<DevicePath> Leftovers => [];

    public Task EnsureReadyAsync(CancellationToken ct) => client.EnsureUnlockedAsync(ct);

    public async Task RemoveFilesAsync(
        IReadOnlyList<DevicePath> files, Action<DevicePath> deleted, ICollection<DevicePath> removed,
        CancellationToken ct)
    {
        foreach (var file in files)
        {
            await client.RemoveFileAsync(file, ct);
            removed.Add(file);
            deleted(file);
        }
    }

    public Task<bool> RemoveEmptyFolderAsync(DevicePath folder, CancellationToken ct) =>
        client.RemoveEmptyFolderAsync(folder, ct);

    // The one instance serves every change: there is nothing to close after one.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public async Task CreateFolderAsync(DevicePath folder, CancellationToken ct)
    {
        await client.CreateFolderAsync(folder, ct);
        if (await _dashboard.FindAsync(folder, ct) is not { IsDirectory: true })
            throw NotCreated(folder);
    }

    internal static AnbernicException NotCreated(DevicePath folder) =>
        new(ErrorKind.Unavailable, $"The handheld did not create {folder}.");

    public async Task ReplaceAsync(DevicePath file, byte[] content, CancellationToken ct)
    {
        try
        {
            await RemovePartFilesAsync([file.Parent!], ct);
            if (await _dashboard.FindAsync(file, ct) is { } existing)
            {
                // Under the name it has on the card, which may differ in letter case.
                file = file.Parent!.Combine(existing.Name);
                await backups.KeepAsync(_dashboard, file, backups.NewReplacedFolder(), ct);
            }
        }
        catch (Exception e) when (e is AnbernicException or IOException or UnauthorizedAccessException)
        {
            throw Untouched(e);
        }

        await client.UploadAsync(file, new MemoryStream(content), content.Length, null, ct);
    }

    /// <summary>
    /// Copies every file into a staging folder first and moves them into place only when all have arrived, so
    /// that a dropped connection leaves the game list and saves as they were.
    /// </summary>
    public async Task StagedAsync(
        string changeId, IReadOnlyList<WriteItem> items, Func<CancellationToken, Task> beforeMoving,
        IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var cards = items.Select(item => item.Destination.Root).Distinct().ToList();
        var staged = items.Select((item, index) => DevicePath.Of(item.Destination.Root,
            item.Destination.Name.Length > MaxStagedName
                ? $"{Staging}/{changeId}/{index}"
                : $"{Staging}/{changeId}/{index}-{item.Destination.Name}")).ToList();

        try
        {
            // Left over from a copy that was cut off.
            await RemoveStagingAsync(cards, ct);
            await RemovePartFilesAsync(items.Select(item => item.Destination.Parent!), ct);
            await UploadAsync(items, staged, progress, ct);

            string? folder = null;
            foreach (var item in items)
                if (await _dashboard.FindAsync(item.Destination, ct) is not null)
                    await backups.KeepAsync(_dashboard, item.Destination, folder ??= backups.NewReplacedFolder(), ct);

            await beforeMoving(ct);
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception e) when (e is AnbernicException or IOException or UnauthorizedAccessException)
        {
            await TryRemoveStagingAsync(cards);
            throw Untouched(e);
        }
        catch (OperationCanceledException)
        {
            await TryRemoveStagingAsync(cards);
            throw;
        }

        // Giving up now would leave old and new files mixed. A move is a rename with its own time limit.
        await MoveAsync(items, staged, CancellationToken.None);

        // Everything is in place. Folders that cannot be removed now are removed by the next copy.
        await TryRemoveStagingAsync(cards);
    }

    /// <summary>The size of what cut-off copies left on a card, which a copy into these folders removes.</summary>
    public async Task<long> LeftoverBytesAsync(
        ICardReader reader, string card, IEnumerable<DevicePath> folders, CancellationToken ct)
    {
        var total = await SizeAsync(reader, DevicePath.Of(card, Staging), ct);
        foreach (var folder in folders.Where(folder => folder.Root == card).Distinct())
            total += (await PartFilesAsync(reader, folder, ct)).Sum(part => part.Bytes);
        return total;
    }

    internal static async Task<IEnumerable<FileEntry>> PartFilesAsync(
        ICardReader reader, DevicePath folder, CancellationToken ct) =>
        (await reader.BrowseAsync(folder, ct))?.Items
            .Where(item => !item.IsDirectory && !item.IsLink && PartFile.Is(item.Name)) ?? [];

    // What a copy over USB left when it was cut off. Only cards are ever written that way.
    private async Task RemovePartFilesAsync(IEnumerable<DevicePath> folders, CancellationToken ct)
    {
        foreach (var folder in folders.Where(folder => folder.IsCard).Distinct())
            foreach (var part in await PartFilesAsync(_dashboard, folder, ct))
                await client.RemoveFileAsync(folder.Combine(part.Name), ct);
    }

    private static async Task<long> SizeAsync(ICardReader reader, DevicePath folder, CancellationToken ct)
    {
        if (await reader.BrowseAsync(folder, ct) is not { } listing) return 0;

        long total = 0;
        foreach (var item in listing.Items.Where(item => !item.IsLink))
            total += item.IsDirectory ? await SizeAsync(reader, folder.Combine(item.Name), ct) : item.Bytes;
        return total;
    }

    internal static AnbernicException Untouched(Exception e) => new(
        e is AnbernicException known ? known.Kind : ErrorKind.Unavailable,
        $"Nothing on the handheld was changed. {e.Message}" +
        (e.Message.Contains("Plan it again") ? "" : " Plan it again to retry."), e);

    private async Task TryRemoveStagingAsync(IEnumerable<string> cards)
    {
        using var limit = new CancellationTokenSource(CleanUpTime);
        try
        {
            await RemoveStagingAsync(cards, limit.Token);
        }
        catch (Exception e) when (e is AnbernicException or OperationCanceledException)
        {
            // Out of reach, most likely: the next copy removes them.
        }
    }

    private async Task RemoveStagingAsync(IEnumerable<string> cards, CancellationToken ct)
    {
        foreach (var card in cards)
            await client.RemoveStagingAsync(DevicePath.Of(card, Staging), ct);
    }

    private async Task UploadAsync(
        IReadOnlyList<WriteItem> items, IReadOnlyList<DevicePath> staged,
        IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var total = items.Sum(item => item.Bytes);
        var meter = new Meter(progress, total);
        long before = 0;
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var message = $"Copying {item.Destination.Name} ({index + 1} of {items.Count})";
            var offset = before;
            await using var content = item.Open();
            await client.UploadAsync(staged[index], content, item.Bytes,
                new Forward(sent => meter.Report(offset + sent, message)), ct);
            before += item.Bytes;
            meter.Report(before, message);
        }
    }

    private async Task MoveAsync(IReadOnlyList<WriteItem> items, IReadOnlyList<DevicePath> staged, CancellationToken ct)
    {
        // Data first, then the files that name it, so that the menu never shows a game that is not all there.
        var order = Enumerable.Range(0, items.Count).OrderBy(index => items[index].Stage).ToList();
        var moved = new List<DevicePath>();
        try
        {
            foreach (var index in order)
            {
                await client.MoveAsync(staged[index], items[index].Destination, ct);
                moved.Add(items[index].Destination);
            }
        }
        catch (AnbernicException e)
        {
            var left = order.Skip(moved.Count).Select(index => items[index].Destination);
            throw new AnbernicException(e.Kind,
                $"The copy stopped part way through. {e.Message} " +
                $"Moved into place: {(moved.Count == 0 ? "nothing" : string.Join(", ", moved))}. " +
                $"Not moved: {string.Join(", ", left)}. Plan it again; files that arrived are skipped.", e);
        }
    }

    /// <summary>Passes each report on at once; System.Progress may deliver them later and out of order.</summary>
    internal sealed class Forward(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    /// <summary>Reports progress often enough to show a long copy is alive, without a message per block.</summary>
    internal sealed class Meter(IProgress<TransferProgress>? progress, long total)
    {
        private static readonly TimeSpan Every = TimeSpan.FromSeconds(1);
        private readonly Stopwatch _since = Stopwatch.StartNew();
        private long _reported;

        public void Report(long done, string message)
        {
            if (done <= _reported || (done < total && _since.Elapsed < Every)) return;

            _reported = done;
            _since.Restart();
            progress?.Report(new TransferProgress(done, total, message));
        }
    }
}
