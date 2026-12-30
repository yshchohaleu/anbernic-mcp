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

        await UsbCalls.CopyAsync(What, source, from =>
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

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UsbCalls.CopyAsync(What,
            new MemoryStream(new byte[100]), Sends(to), new Reports(_ => cancel.Cancel()), Plenty, cancel.Token));

        Assert.Equal(4, to.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_problem_with_the_file_on_the_PC_comes_out_as_it_is(bool writing)
    {
        var full = new IOException("There is not enough space on the disk.");

        var error = await Assert.ThrowsAsync<IOException>(() => UsbCalls.CopyAsync(What, new Broken(full), stream =>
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
        var error = await Assert.ThrowsAsync<AnbernicException>(() => UsbCalls.CopyAsync(What,
            new MemoryStream(), _ => throw Wrapped(new InvalidOperationException("The device is gone.")), null,
            Plenty, Ct));

        Assert.Equal((ErrorKind.Unavailable, "The USB cable: The device is gone."), (error.Kind, error.Message));
    }

    [Fact]
    public async Task A_missing_file_is_not_found()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => UsbCalls.RunAsync<int>(What,
            () => throw new FileNotFoundException("File x not found."), Plenty, Ct));

        Assert.Equal((ErrorKind.NotFound, "The USB cable: File x not found."), (error.Kind, error.Message));
    }

    [Fact]
    public async Task A_call_gives_back_what_it_found_and_keeps_the_server_s_own_errors()
    {
        var own = new AnbernicException(ErrorKind.Refused, "That is a folder.");

        Assert.Equal(7, await UsbCalls.RunAsync(What, () => 7, Plenty, Ct));
        Assert.Same(own, await Assert.ThrowsAsync<AnbernicException>(
            () => UsbCalls.RunAsync<int>(What, () => throw own, Plenty, Ct)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_that_gets_nowhere_is_given_up(bool cancelled)
    {
        using var release = new ManualResetEventSlim();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        if (cancelled) cancel.CancelAfter(TimeSpan.FromMilliseconds(200));

        var error = await Record.ExceptionAsync(() => UsbCalls.RunAsync(What, () =>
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

        var error = await Assert.ThrowsAsync<AnbernicException>(() => UsbCalls.CopyAsync(What,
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

    [Fact]
    public async Task A_slow_copy_that_keeps_moving_is_not_given_up()
    {
        var to = new MemoryStream();

        await UsbCalls.CopyAsync(What, new MemoryStream(new byte[10]), Sends(to, piece: 1, pause: 100), null,
            TimeSpan.FromMilliseconds(500), Ct);

        Assert.Equal(10, to.Length);
    }
}
