using AnbernicMcp.Changes;

namespace AnbernicMcp.Tests;

public class CopiesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Far longer than anything here takes: a test that runs into it has failed.
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    // How long a call waits for a copy before it answers, where the copy is meant to outlast that.
    private static readonly TimeSpan Briefly = TimeSpan.FromMilliseconds(200);

    /// <summary>A copy that goes on until the test ends it, and stops when told to.</summary>
    private sealed class Work
    {
        private readonly TaskCompletionSource<string> _end = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IProgress<TransferProgress> Progress { get; private set; } = null!;

        public CancellationToken Stop { get; private set; }

        public Task Started => _started.Task.WaitAsync(Soon, Ct);

        public async Task<string> RunAsync(IProgress<TransferProgress> progress, CancellationToken stop)
        {
            (Progress, Stop) = (progress, stop);
            _started.SetResult();
            return await _end.Task.WaitAsync(stop);
        }

        public void Reports(string message, long done = 1, long total = 2) =>
            Progress.Report(new TransferProgress(done, total, message));

        public void End(string said) => _end.SetResult(said);

        public void Fail(Exception e) => _end.SetException(e);
    }

    private sealed class Heard : IProgress<TransferProgress>
    {
        public List<string> Messages { get; } = [];

        public void Report(TransferProgress value) => Messages.Add(value.Message);
    }

    private static Copies Waiting(TimeSpan patience) => new(TimeProvider.System, patience);

    private static Task<string> Run(Copies copies, Work work, string id = "a1") =>
        copies.RunAsync(id, work.RunAsync, null, Ct).WaitAsync(Soon, Ct);

    private static async Task<string> EndOf(Copies copies, string id = "a1")
    {
        while (true)
        {
            var said = await copies.CheckAsync(id, null, Ct).WaitAsync(Soon, Ct);
            if (!said.StartsWith("Not finished", StringComparison.Ordinal)) return said;
        }
    }

    [Fact]
    public async Task A_short_copy_answers_with_how_it_ended()
    {
        var copies = Waiting(Soon);

        Assert.Equal("Copied.", await copies.RunAsync("a1", (_, _) => Task.FromResult("Copied."), null, Ct));
        copies.EnsureNoneRunning();
    }

    [Fact]
    public async Task A_long_copy_is_answered_while_it_goes_on()
    {
        var copies = Waiting(Briefly);
        var work = new Work();

        var said = await Run(copies, work);

        Assert.StartsWith("Not finished", said);
        Assert.Contains("check_copy with id a1", said);
        Assert.False(work.Stop.IsCancellationRequested);

        work.End("Copied.");
        Assert.Equal("Copied.", await EndOf(copies));
    }

    [Fact]
    public async Task The_answer_says_how_far_the_copy_is()
    {
        var copies = Waiting(TimeSpan.FromSeconds(1));
        var work = new Work();
        var call = Run(copies, work);
        await work.Started;

        work.Reports("Copying x.zip over USB, do not unplug (1 of 2)", done: 312, total: 1000);

        var said = await call;
        Assert.Contains("31%", said);
        Assert.Contains("Copying x.zip over USB, do not unplug (1 of 2)", said);
    }

    [Fact]
    public async Task Progress_goes_to_the_call_that_is_waiting()
    {
        var copies = Waiting(TimeSpan.FromSeconds(1));
        var work = new Work();
        Heard first = new(), second = new();
        var call = copies.RunAsync("a1", work.RunAsync, first, Ct);
        await work.Started;
        work.Reports("one");
        await call.WaitAsync(Soon, Ct);

        // Nobody is listening: the call has answered, and takes no more progress.
        work.Reports("two");
        var check = copies.CheckAsync("a1", second, Ct);
        work.Reports("three");
        work.End("Copied.");
        await check.WaitAsync(Soon, Ct);

        Assert.Equal(["one"], first.Messages);
        Assert.Equal(["three"], second.Messages);
    }

    [Fact]
    public async Task Giving_up_the_call_that_started_a_copy_stops_it()
    {
        var copies = Waiting(Soon);
        var work = new Work();
        using var givenUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var call = copies.RunAsync("a1", work.RunAsync, null, givenUp.Token);
        await work.Started;

        await givenUp.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Soon, Ct));
        Assert.True(work.Stop.IsCancellationRequested);
    }

    [Fact]
    public async Task Once_the_call_has_answered_giving_it_up_does_not_stop_the_copy()
    {
        var copies = Waiting(Briefly);
        var work = new Work();
        using var givenUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await copies.RunAsync("a1", work.RunAsync, null, givenUp.Token).WaitAsync(Soon, Ct);

        await givenUp.CancelAsync();

        Assert.False(work.Stop.IsCancellationRequested);
    }

    [Fact]
    public async Task Giving_up_asking_does_not_stop_the_copy()
    {
        var copies = Waiting(TimeSpan.FromSeconds(1));
        var work = new Work();
        await Run(copies, work);
        using var givenUp = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var check = copies.CheckAsync("a1", null, givenUp.Token);

        await givenUp.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => check.WaitAsync(Soon, Ct));
        Assert.False(work.Stop.IsCancellationRequested);
    }

    [Fact]
    public async Task A_failure_after_the_answer_is_told_to_whoever_asks()
    {
        var copies = Waiting(Briefly);
        var work = new Work();
        await Run(copies, work);

        work.Fail(new AnbernicException(ErrorKind.Unavailable, "The copy broke."));

        Assert.Equal("The copy broke.", (await Assert.ThrowsAsync<AnbernicException>(() => EndOf(copies))).Message);
        Assert.Equal("The copy broke.", (await Assert.ThrowsAsync<AnbernicException>(() => EndOf(copies))).Message);
    }

    [Fact]
    public async Task While_a_copy_goes_on_nothing_else_is_done_with_the_handheld()
    {
        var copies = Waiting(Briefly);
        var work = new Work();
        await Run(copies, work);

        var refused = Assert.Throws<AnbernicException>(copies.EnsureNoneRunning);
        Assert.Equal(ErrorKind.Busy, refused.Kind);
        Assert.Contains("check_copy with id a1", refused.Message);
        var second = await Assert.ThrowsAsync<AnbernicException>(() => Run(copies, new Work(), "b2"));
        Assert.Equal(ErrorKind.Busy, second.Kind);

        work.End("Copied.");
        await EndOf(copies);
        copies.EnsureNoneRunning();
        Assert.Equal("Next.", await copies.RunAsync("b2", (_, _) => Task.FromResult("Next."), null, Ct));
    }

    [Fact]
    public async Task A_copy_can_be_stopped_after_the_call_has_answered()
    {
        var copies = Waiting(Briefly);
        var work = new Work();
        await Run(copies, work);

        var said = await copies.StopAsync("a1", Ct).WaitAsync(Soon, Ct);

        Assert.True(work.Stop.IsCancellationRequested);
        Assert.StartsWith("Stopped", said);
        Assert.Contains("Nothing on the handheld was changed", said);
        Assert.Equal(said, await EndOf(copies));
    }

    // Only a stop that was asked for is known to have left the handheld as it was.
    [Fact]
    public async Task A_copy_that_was_cut_off_unasked_is_not_said_to_have_been_stopped()
    {
        var copies = Waiting(Briefly);
        var work = new Work();
        await Run(copies, work);

        work.Fail(new OperationCanceledException());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => EndOf(copies));
    }

    [Fact]
    public async Task A_copy_that_is_past_stopping_finishes_and_says_so()
    {
        var copies = Waiting(Briefly);
        var end = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await copies.RunAsync("a1", (_, _) => end.Task, null, Ct).WaitAsync(Soon, Ct);

        var said = await copies.StopAsync("a1", Ct).WaitAsync(Soon, Ct);

        Assert.StartsWith("Not finished", said);
        Assert.Contains("asked to stop", said);
        end.SetResult("Copied.");
        Assert.Equal("Copied.", await EndOf(copies));
    }

    [Fact]
    public async Task A_copy_nobody_knows_of_says_what_may_have_happened()
    {
        var unknown = await Assert.ThrowsAsync<AnbernicException>(() => Waiting(Soon).CheckAsync("0000", null, Ct));

        Assert.Equal(ErrorKind.NotFound, unknown.Kind);
        Assert.Contains("restarted", unknown.Message);
    }
}
