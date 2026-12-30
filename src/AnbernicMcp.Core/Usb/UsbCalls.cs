using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace AnbernicMcp.Usb;

/// <summary>
/// Runs the calls of a USB library, which block, copy on a thread of their own and wrap what goes wrong. Every
/// failure comes out as an AnbernicException, and giving up as an OperationCanceledException. Each call says what it
/// is doing, so that one given up is named.
/// </summary>
/// <remarks>
/// The library runs every call of the process on one thread. So while a call that was given up has not ended, no
/// other is made: it would only wait behind that one, and what it asked for would happen later.
/// </remarks>
public sealed class UsbCalls
{
    // The calls given up for want of an answer that are still running, with what each was doing.
    private readonly ConcurrentDictionary<Task, string> _unanswered = new();

    /// <summary>Whether a call is still running that has had no answer.</summary>
    public bool Busy => !_unanswered.IsEmpty;

    public async Task<T> RunAsync<T>(string what, Func<T> call, TimeSpan allowance, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureFree();
        var work = Task.Run(call, CancellationToken.None);
        try
        {
            return await work.WaitAsync(allowance, ct);
        }
        catch (Exception) when (!work.IsCompleted)
        {
            Abandon(work);
            ct.ThrowIfCancellationRequested();
            Remember(work, what);
            throw Unanswered($"The USB cable: the handheld did not answer in time while {what}.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw Translated(e);
        }
    }

    /// <summary>
    /// Runs a copy the library makes from or into <paramref name="data"/>, which stays open. The copy is given up
    /// after <paramref name="stall"/> with nothing moving, however long it takes in all.
    /// </summary>
    public async Task CopyAsync(
        string what, Stream data, Action<Stream> copy, IProgress<long>? moved, TimeSpan stall, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureFree();
        var watched = new Watched(data, moved, ct);
        var work = Task.Run(() => copy(watched), CancellationToken.None);
        while (!work.IsCompleted)
        {
            var left = stall - watched.Idle;
            if (left <= TimeSpan.Zero)
            {
                watched.Stop();
                Abandon(work);
                Remember(work, what);
                ct.ThrowIfCancellationRequested();
                throw Unanswered($"The USB cable: the copy stopped moving while {what}.");
            }

            // Cancelling is not waited for here: the library is told when it next moves a piece, and takes a
            // while to stop, during which it still holds the stream.
            await work.WaitAsync(left).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        // What the stream threw says what happened, better than what the library made of it.
        if (watched.Problem is { } problem) ExceptionDispatchInfo.Throw(problem);
        if (work.IsCompletedSuccessfully) return;

        ct.ThrowIfCancellationRequested();
        throw Translated(work.Exception!.InnerException!);
    }

    private static AnbernicException Translated(Exception e)
    {
        while (e is AggregateException { InnerException: { } inner }) e = inner;

        return e as AnbernicException ?? new AnbernicException(
            e is FileNotFoundException or DirectoryNotFoundException ? ErrorKind.NotFound : ErrorKind.Unavailable,
            $"The USB cable: {e.Message}", e);
    }

    private static AnbernicException Unanswered(string message) =>
        new(ErrorKind.Unavailable, message) { CableUnanswered = true };

    private void EnsureFree()
    {
        if (_unanswered.Values.FirstOrDefault() is { } what)
            throw Unanswered(
                $"The USB cable is still busy: no answer yet while {what}. " +
                "If it stays so, unplug the cable and plug it in again.");
    }

    private void Remember(Task work, string what)
    {
        _unanswered[work] = what;
        _ = work.ContinueWith(done => _unanswered.TryRemove(done, out _), TaskScheduler.Default);
    }

    // It goes on where nobody waits for it. What it throws then is nobody's business.
    private static void Abandon(Task work) =>
        _ = work.ContinueWith(done => _ = done.Exception, TaskContinuationOptions.OnlyOnFaulted);

    /// <summary>The stream the library is given: it counts what moves, and throws once the copy is to stop.</summary>
    private sealed class Watched(Stream inner, IProgress<long>? moved, CancellationToken ct) : Stream
    {
        private long _count;
        private long _last = Stopwatch.GetTimestamp();
        private volatile bool _stopped;

        /// <summary>How long nothing has moved.</summary>
        public TimeSpan Idle => Stopwatch.GetElapsedTime(Interlocked.Read(ref _last));

        /// <summary>The first thing this stream threw.</summary>
        public Exception? Problem { get; private set; }

        public void Stop() => _stopped = true;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            try
            {
                Check();
                var read = inner.Read(buffer);
                Moved(read);
                return read;
            }
            catch (Exception e)
            {
                Problem ??= e;
                throw;
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            try
            {
                Check();
                inner.Write(buffer);
                Moved(buffer.Length);
            }
            catch (Exception e)
            {
                Problem ??= e;
                throw;
            }
        }

        private void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (_stopped) throw new OperationCanceledException("The copy was given up.");
        }

        private void Moved(int bytes)
        {
            Interlocked.Exchange(ref _last, Stopwatch.GetTimestamp());
            if (bytes == 0) return;

            _count += bytes;
            moved?.Report(_count);
        }
    }
}
