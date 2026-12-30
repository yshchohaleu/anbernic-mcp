using System.Diagnostics;
using System.Text;
using AnbernicMcp.Usb;

namespace AnbernicMcp.Tests;

/// <summary>
/// Running the calls of a USB library, which block, copy on a thread of their own and wrap what goes wrong.
/// </summary>
public class UsbCallTests
{
    private static readonly TimeSpan Plenty = TimeSpan.FromSeconds(30);

    // What a call is for, as the message about giving it up says it.
    private const string What = "renaming mmc/a.part to b";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly UsbCalls _calls = new();

    private sealed class Reports(Action<long> report) : IProgress<long>
    {
        public void Report(long value) => report(value);
    }

    /// <summary>A file on the PC that will not be written or read.</summary>
    private sealed class Broken(Exception thrown) : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw thrown;
        public override int Read(Span<byte> buffer) => throw thrown;
        public override void Write(byte[] buffer, int offset, int count) => throw thrown;
        public override void Write(ReadOnlySpan<byte> buffer) => throw thrown;
    }

    private static AggregateException Wrapped(Exception e) => new("Exception inside ThreadSafeWorker", e);

    // What the library does when it sends: read the stream to its end, a piece at a time.
    private static Action<Stream> Sends(Stream to, int piece = 4, int pause = 0) => from =>
    {
        try
        {
            var buffer = new byte[piece];
            int read;
            while ((read = from.Read(buffer, 0, buffer.Length)) > 0)
            {
                Thread.Sleep(pause);
                to.Write(buffer, 0, read);
            }
        }
        catch (Exception e)
        {
            throw Wrapped(e);
        }
    };

    [Fact]
    public async Task A_copy_reads_the_stream_it_is_given_and_says_how_far_it_is()
    {
        var source = new MemoryStream("abcdefghij"u8.ToArray());
        var to = new MemoryStream();
        var moved = new List<long>();
        (long Length, bool CanSeek) seen = default;

        await _calls.CopyAsync(What, source, from =>
        {
            seen = (from.Length, from.CanSeek);
            Sends(to)(from);
        }, new Reports(moved.Add), Plenty, Ct);

        Assert.Equal((10, true), seen);
        Assert.Equal("abcdefghij", Encoding.ASCII.GetString(to.ToArray()));
        Assert.Equal([4, 8, 10], moved);
        Assert.True(source.CanRead);
    }

    [Fact]
    public async Task Cancelling_a_copy_is_giving_up_however_the_library_says_it()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var to = new MemoryStream();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _calls.CopyAsync(What,
            new MemoryStream(new byte[100]), Sends(to), new Reports(_ => cancel.Cancel()), Plenty, cancel.Token));

        Assert.Equal(4, to.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_problem_with_the_file_on_the_PC_comes_out_as_it_is(bool writing)
    {
        var full = new IOException("There is not enough space on the disk.");

        var error = await Assert.ThrowsAsync<IOException>(() => _calls.CopyAsync(What, new Broken(full), stream =>
        {
            try
            {
                if (writing) stream.Write(new byte[1]);
                else _ = stream.Read(new byte[1]);
            }
            catch (Exception e)
            {
                throw Wrapped(e);
            }
        }, null, Plenty, Ct));

        Assert.Same(full, error);
    }

    [Fact]
    public async Task What_the_library_throws_is_a_USB_error()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => _calls.CopyAsync(What,
            new MemoryStream(), _ => throw Wrapped(new InvalidOperationException("The device is gone.")), null,
            Plenty, Ct));

        Assert.Equal((ErrorKind.Unavailable, "The USB cable: The device is gone."), (error.Kind, error.Message));
    }

    [Fact]
    public async Task A_missing_file_is_not_found()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => _calls.RunAsync<int>(What,
            () => throw new FileNotFoundException("File x not found."), Plenty, Ct));

        Assert.Equal((ErrorKind.NotFound, "The USB cable: File x not found."), (error.Kind, error.Message));
    }

    [Fact]
    public async Task A_call_gives_back_what_it_found_and_keeps_the_server_s_own_errors()
    {
        var own = new AnbernicException(ErrorKind.Refused, "That is a folder.");

        Assert.Equal(7, await _calls.RunAsync(What, () => 7, Plenty, Ct));
        Assert.Same(own, await Assert.ThrowsAsync<AnbernicException>(
            () => _calls.RunAsync<int>(What, () => throw own, Plenty, Ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_that_gets_nowhere_is_given_up(bool cancelled)
    {
        using var release = new ManualResetEventSlim();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        if (cancelled) cancel.CancelAfter(TimeSpan.FromMilliseconds(200));

        var error = await Record.ExceptionAsync(() => _calls.RunAsync(What, () =>
        {
            release.Wait(Plenty);
            return 0;
        }, cancelled ? Plenty : TimeSpan.FromMilliseconds(200), cancel.Token));
        release.Set();

        if (cancelled) Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.Equal($"The USB cable: the handheld did not answer in time while {What}.",
            Assert.IsType<AnbernicException>(error).Message);
    }

    [Fact]
    public async Task A_copy_where_nothing_moves_is_given_up_and_stopped()
    {
        var after = new TaskCompletionSource<Exception?>();

        var error = await Assert.ThrowsAsync<AnbernicException>(() => _calls.CopyAsync(What,
            new MemoryStream(new byte[8]), from =>
            {
                _ = from.Read(new byte[4]);
                Thread.Sleep(900);
                try
                {
                    _ = from.Read(new byte[4]);
                    after.SetResult(null);
                }
                catch (Exception e)
                {
                    after.SetResult(e);
                }
            }, null, TimeSpan.FromMilliseconds(200), Ct));

        Assert.Equal($"The USB cable: the copy stopped moving while {What}.", error.Message);
        // The library is stopped too, when it next asks for more.
        Assert.IsAssignableFrom<OperationCanceledException>(await after.Task);
    }

    private Task<int> GiveUp(ManualResetEventSlim release) => _calls.RunAsync(What, () =>
    {
        release.Wait(Plenty);
        return 0;
    }, TimeSpan.FromMilliseconds(200), Ct);

    // The call that was given up ends on its own time, after it has been let go.
    private async Task CableFreedAsync()
    {
        for (var tries = 0; tries < 200; tries++)
        {
            var error = await Record.ExceptionAsync(() => _calls.RunAsync("listing mmc", () => 0, Plenty, Ct));
            if (error is null) return;
            await Task.Delay(20, Ct);
        }

        Assert.Fail("The cable was never free again.");
    }

    // The library has one thread for every call: behind a stuck one, the next would wait its whole allowance.
    [Fact]
    public async Task While_a_call_has_no_answer_no_other_is_made()
    {
        using var release = new ManualResetEventSlim();
        var first = await Assert.ThrowsAsync<AnbernicException>(() => GiveUp(release));
        var made = false;
        var clock = Stopwatch.StartNew();

        var call = await Assert.ThrowsAsync<AnbernicException>(
            () => _calls.RunAsync("listing mmc", () => made = true, Plenty, Ct));
        var copy = await Assert.ThrowsAsync<AnbernicException>(
            () => _calls.CopyAsync("sending mmc/a", new MemoryStream(), _ => made = true, null, Plenty, Ct));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        Assert.False(made);
        Assert.True(first.CableUnanswered && call.CableUnanswered && copy.CableUnanswered);
        Assert.Equal(
            $"The USB cable is still busy: no answer yet while {What}. " +
            "If it stays so, unplug the cable and plug it in again.", call.Message);

        release.Set();
        await CableFreedAsync();
    }

    [Fact]
    public async Task A_copy_that_stopped_moving_holds_the_next_call_too()
    {
        using var release = new ManualResetEventSlim();
        var stalled = await Assert.ThrowsAsync<AnbernicException>(() => _calls.CopyAsync(What,
            new MemoryStream(), _ => release.Wait(Plenty), null, TimeSpan.FromMilliseconds(200), Ct));

        var next = await Assert.ThrowsAsync<AnbernicException>(
            () => _calls.RunAsync("listing mmc", () => 0, Plenty, Ct));

        Assert.True(stalled.CableUnanswered && next.CableUnanswered);
        release.Set();
        await CableFreedAsync();
    }

    // Giving a call up on purpose says nothing about the handheld: a long first listing is only slow.
    [Fact]
    public async Task A_cancelled_call_holds_nothing_up()
    {
        using var release = new ManualResetEventSlim();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _calls.RunAsync(What, () =>
        {
            release.Wait(Plenty);
            return 0;
        }, Plenty, cancel.Token));

        Assert.Equal(1, await _calls.RunAsync("listing mmc", () => 1, Plenty, Ct));

        release.Set();
    }

    [Fact]
    public async Task A_slow_copy_that_keeps_moving_is_not_given_up()
    {
        var to = new MemoryStream();

        await _calls.CopyAsync(What, new MemoryStream(new byte[10]), Sends(to, piece: 1, pause: 100), null,
            TimeSpan.FromMilliseconds(500), Ct);

        Assert.Equal(10, to.Length);
    }
}
