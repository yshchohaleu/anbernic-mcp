using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Usb;

namespace AnbernicMcp.Reading;

/// <summary>
/// Reads the two cards over the USB cable, which needs neither Wi-Fi nor a code. What is not on the cards is not on
/// the cable, and is read through <paramref name="others"/>.
/// </summary>
/// <remarks>
/// The connection is made when the cards are first asked for something, and closed with the reader.
/// <para>
/// Windows remembers the size and date of a file from when it first saw it, and muOS does not say when it replaces one
/// file by another, so what Windows lists of them may be old. The handheld is asked about each item instead. Where
/// there are many, and <paramref name="wifi"/> is given and the dashboard answers, only about those of which the two
/// do not tell the same.
/// </para>
/// </remarks>
public sealed class UsbReader(
    Func<CancellationToken, Task<IUsbCards?>> open, ICardReader others, WifiCheck? wifi = null) : ICardReader
{
    // Asking the handheld takes some 20 ms an item. Above this many, the dashboard is asked too, to spare most of it.
    private const int Many = 100;

    private IUsbCards? _cards;

    /// <summary>A reader over a connection that is already open, which is now the reader's to close.</summary>
    public UsbReader(IUsbCards cards, ICardReader others, WifiCheck? wifi = null)
        : this(_ => Task.FromResult<IUsbCards?>(cards), others, wifi) => _cards = cards;

    public bool OverUsb => true;

    public async Task<IReadOnlyList<string>> CardsAsync(CancellationToken ct)
    {
        var cards = await ConnectAsync(ct);
        return [.. new[] { "mmc", "sdcard" }.Where(card => cards.Capacity(card) is not null)];
    }

    public async Task<Listing?> BrowseAsync(DevicePath folder, CancellationToken ct)
    {
        if (!OnCable(folder)) return await others.BrowseAsync(folder, ct);

        var cards = await ConnectAsync(ct);
        if (cards.Capacity(folder.Root) is not { } total || await cards.ListAsync(folder, ct) is not { } listed)
            return null;

        var shown = listed.Count > Many ? await ShownAsync(folder, ct) : null;
        var items = new List<FileEntry>(listed.Count);
        foreach (var entry in listed)
        {
            var told = Told(entry.Name, entry.IsDirectory, entry.Bytes, entry.Modified);
            items.Add(Item(shown?.Contains(told) == true ? entry : await cards.AskAsync(folder, entry, ct)));
        }

        return new Listing(false, total, cards.FreeBytes(folder.Root) ?? 0, items);
    }

    // Only the one is asked about: a folder of a thousand games need not be.
    public async Task<FileEntry?> FindAsync(DevicePath path, CancellationToken ct)
    {
        if (!OnCable(path)) return await others.FindAsync(path, ct);

        var cards = await ConnectAsync(ct);
        if (path.Parent is not { } folder || cards.Capacity(path.Root) is null ||
            await cards.ListAsync(folder, ct) is not { } listed)
            return null;

        // As the card does: the same name first, then one that differs only in letter case.
        var entry = listed.FirstOrDefault(entry => entry.Name == path.Name)
            ?? listed.FirstOrDefault(entry => entry.Name.Equals(path.Name, StringComparison.OrdinalIgnoreCase));
        return entry is null ? null : Item(await cards.AskAsync(folder, entry, ct));
    }

    // The names are enough to count, so the handheld is asked about none of them.
    public async Task<int?> CountAsync(DevicePath folder, CancellationToken ct)
    {
        if (!OnCable(folder)) return await others.CountAsync(folder, ct);

        var cards = await ConnectAsync(ct);
        return cards.Capacity(folder.Root) is null ? null : (await cards.ListAsync(folder, ct))?.Count;
    }

    public async Task DownloadAsync(
        DevicePath file, Stream destination, CancellationToken ct, IProgress<long>? received = null)
    {
        if (!OnCable(file))
        {
            await others.DownloadAsync(file, destination, ct, received);
            return;
        }

        // Over the dashboard a download that ends early is an error. The cable may not say, so the bytes are counted.
        long size;
        var arrived = 0L;
        await using (var counted = new Sink(piece =>
        {
            destination.Write(piece);
            arrived += piece.Length;
        }))
        {
            size = await (await ConnectAsync(ct)).DownloadAsync(file, counted, received, ct);
        }

        if (arrived < size)
            throw new AnbernicException(ErrorKind.Unavailable,
                $"Only {arrived} of the {size} bytes of {file} arrived over USB. Try again.");
    }

    // There is no reading part of a file over the cable: all of it comes, and only the part asked for is kept.
    public async Task<byte[]> ReadStartAsync(DevicePath file, int maxBytes, CancellationToken ct)
    {
        if (!OnCable(file)) return await others.ReadStartAsync(file, maxBytes, ct);

        var kept = new List<byte>();
        await using var sink = new Sink(piece => kept.AddRange(piece[..Math.Min(piece.Length, maxBytes - kept.Count)]));
        await DownloadAsync(file, sink, ct);
        return [.. kept];
    }

    public async Task<byte[]> ReadTailAsync(DevicePath file, int maxBytes, CancellationToken ct)
    {
        if (!OnCable(file)) return await others.ReadTailAsync(file, maxBytes, ct);

        var kept = new List<byte>();
        await using var sink = new Sink(piece =>
        {
            kept.AddRange(piece);
            // Trimmed now and then, not at every piece.
            if (kept.Count > 2 * maxBytes) kept.RemoveRange(0, kept.Count - maxBytes);
        });
        await DownloadAsync(file, sink, ct);
        return [.. kept.TakeLast(maxBytes)];
    }

    public ValueTask DisposeAsync() => _cards?.DisposeAsync() ?? ValueTask.CompletedTask;

    private static bool OnCable(DevicePath path) => path.Root is "mmc" or "sdcard";

    private static FileEntry Item(UsbEntry entry) =>
        new(entry.Name, entry.IsDirectory, false, entry.Bytes, entry.Modified);

    // What two listings agree on when they tell the same of an item. Dates are told to the second, and a folder has
    // no size to tell.
    private static (string, bool, long, long) Told(string name, bool folder, long bytes, DateTimeOffset modified) =>
        (name, folder, folder ? 0 : bytes, modified.ToUnixTimeSeconds());

    /// <summary>What the dashboard tells of a folder, or null when it is not asked or does not say.</summary>
    private async Task<HashSet<(string, bool, long, long)>?> ShownAsync(DevicePath folder, CancellationToken ct)
    {
        if (wifi is null) return null;

        Listing? listing = null;
        await wifi.AskAsync(async limit =>
        {
            listing = await others.BrowseAsync(folder, limit);
            return null;
        }, ct);

        return listing?.Items
            .Select(item => Told(item.Name, item.IsDirectory, item.Bytes, item.Modified))
            .ToHashSet();
    }

    private async Task<IUsbCards> ConnectAsync(CancellationToken ct) =>
        _cards ??= await open(ct)
            ?? throw new AnbernicException(ErrorKind.Unavailable,
                "The handheld is no longer on the USB cable. Plan it again.");

    private delegate void Take(ReadOnlySpan<byte> piece);

    /// <summary>A stream that is only written to, and hands each piece on.</summary>
    private sealed class Sink(Take take) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => take(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer) => take(buffer);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            take(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            take(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
