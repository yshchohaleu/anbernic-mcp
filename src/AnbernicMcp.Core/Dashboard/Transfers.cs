using System.Net;

namespace AnbernicMcp.Dashboard;

/// <summary>Gives up on a copy only when nothing has moved for a while, however long the whole copy takes.</summary>
internal sealed class StallTimer : IDisposable
{
    public static readonly TimeSpan NoProgress = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _source;

    public StallTimer(CancellationToken ct)
    {
        _source = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _source.CancelAfter(NoProgress);
    }

    public CancellationToken Token => _source.Token;

    public void Reset(TimeSpan? allowance = null) => _source.CancelAfter(allowance ?? NoProgress);

    public void Dispose() => _source.Dispose();
}

/// <summary>An upload body with a known length (the dashboard refuses chunked uploads) that reports progress.</summary>
internal sealed class ProgressContent(Stream source, long length, IProgress<long>? sent, StallTimer stall) : HttpContent
{
    // Once everything is sent the handheld still has to flush it to the card before answering.
    private static readonly TimeSpan FlushAllowance = TimeSpan.FromMinutes(5);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, stall.Token);

    protected override async Task SerializeToStreamAsync(
        Stream stream, TransportContext? context, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long total = 0;
        while (total < length)
        {
            var wanted = (int)Math.Min(buffer.Length, length - total);
            var read = await source.ReadAsync(buffer.AsMemory(0, wanted), cancellationToken);
            if (read == 0) throw new IOException("The file became shorter while it was being sent.");

            await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            total += read;
            stall.Reset();
            sent?.Report(total);
        }

        stall.Reset(FlushAllowance);
    }

    protected override bool TryComputeLength(out long computed)
    {
        computed = length;
        return true;
    }
}
