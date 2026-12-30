using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Usb;

namespace AnbernicMcp.Reading;

/// <summary>
/// Reads the two cards over the USB cable, which needs neither Wi-Fi nor a code. What is not on the cards is not on
/// the cable, and is read through <paramref name="others"/>.
/// </summary>
/// <remarks>The connection is made when the cards are first asked for something, and closed with the reader.</remarks>
public sealed class UsbReader(Func<CancellationToken, Task<IUsbCards?>> open, ICardReader others) : ICardReader
{
    // The sizes listed so far, to tell a file that has arrived from one that has arrived in part.
    private readonly Dictionary<string, long> _sizes = new(StringComparer.OrdinalIgnoreCase);
    private IUsbCards? _cards;

    /// <summary>A reader over a connection that is already open, which is now the reader's to close.</summary>
    public UsbReader(IUsbCards cards, ICardReader others)
        : this(_ => Task.FromResult<IUsbCards?>(cards), others) => _cards = cards;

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
        if (cards.Capacity(folder.Root) is not { } total || await cards.ListAsync(folder, ct) is not { } entries)
            return null;

        foreach (var entry in entries.Where(entry => !entry.IsDirectory))
            _sizes[$"{folder}/{entry.Name}"] = entry.Bytes;

        return new Listing(false, total, cards.FreeBytes(folder.Root) ?? 0,
        [
            .. entries.Select(entry =>
                new FileEntry(entry.Name, entry.IsDirectory, false, entry.Bytes, entry.Modified)),
        ]);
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
        var size = await SizeAsync(file, ct);
        var arrived = 0L;
        await using (var counted = new Sink(piece =>
        {
            destination.Write(piece);
            arrived += piece.Length;
        }))
        {
            await (await ConnectAsync(ct)).DownloadAsync(file, counted, received, ct);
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

    /// <summary>The size a file is listed with, or null when it is not listed.</summary>
    private async Task<long?> SizeAsync(DevicePath file, CancellationToken ct)
    {
        if (!_sizes.ContainsKey(file.ToString()) && file.Parent is { } folder) await BrowseAsync(folder, ct);
        return _sizes.TryGetValue(file.ToString(), out var size) ? size : null;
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
