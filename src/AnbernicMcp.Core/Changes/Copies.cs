using System.Security.Cryptography;

namespace AnbernicMcp.Changes;

/// <summary>
/// Runs a copy on its own, so that it goes on after the call that started it has answered. The program that calls the
/// server gives a call only so long (the Claude desktop app, 3 minutes), then cancels it and restarts the server, and
/// either stops a copy. One runs at a time, and nothing else is done with the handheld meanwhile.
/// </summary>
/// <param name="patience">How long a call waits for a copy to end before it answers that the copy goes on.</param>
public sealed class Copies(TimeProvider time, TimeSpan patience)
{
    private readonly Lock _gate = new();

    // Those whose end no call has been told of: whoever asks by id is told then.
    private readonly Dictionary<string, Copy> _untold = [];
    private Copy? _latest;

    public static string NewId() => RandomNumberGenerator.GetHexString(12, lowercase: true);

    /// <summary>
    /// Starts <paramref name="work"/> and answers with what it says, or, when it takes longer than the patience, with
    /// where it is. Giving the call up before it has answered stops the work.
    /// </summary>
    public async Task<string> RunAsync(
        string id, Func<IProgress<TransferProgress>, CancellationToken, Task<string>> work,
        IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        Copy copy;
        lock (_gate)
        {
            EnsureNoneRunning();
            _latest = copy = new Copy(id);
            copy.Listen(progress);
            copy.Start(work);
        }

        var told = false;
        try
        {
            if (!await EndsInTimeAsync(copy, ct)) return copy.Unfinished();

            told = true;
            return await copy.Task;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            copy.Stop();
            throw;
        }
        finally
        {
            copy.Listen(null);
            if (!told)
                lock (_gate) _untold[id] = copy;
        }
    }

    /// <summary>How a copy ended, waiting up to the patience for it to. Giving this up leaves the copy alone.</summary>
    public async Task<string> CheckAsync(string id, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var copy = Find(id);
        copy.Listen(progress);
        try
        {
            return await EndsInTimeAsync(copy, ct) ? await copy.OutcomeAsync() : copy.Unfinished();
        }
        finally
        {
            copy.Listen(null);
        }
    }

    /// <summary>Asks a copy to stop, which it does up to where its files are put in place.</summary>
    public async Task<string> StopAsync(string id, CancellationToken ct)
    {
        var copy = Find(id);
        copy.Stop();
        return await EndsInTimeAsync(copy, ct) ? await copy.OutcomeAsync() : copy.Unfinished();
    }

    public void EnsureNoneRunning()
    {
        lock (_gate)
            if (_latest is { Task.IsCompleted: false } running)
                throw new AnbernicException(ErrorKind.Busy,
                    $"A copy is still going on ({running.SoFar()}), and nothing else is done with the handheld " +
                    $"until it ends. Call check_copy with id {running.Id} until it says how it ended.");
    }

    private Copy Find(string id)
    {
        lock (_gate)
        {
            if (_latest is { Task.IsCompleted: false } running && running.Id == id) return running;
            if (_untold.TryGetValue(id, out var copy)) return copy;
        }

        throw new AnbernicException(ErrorKind.NotFound,
            $"There is no copy '{id}' to tell of. Either the call that started it said how it ended, or the server " +
            "was restarted since, which stops a copy part way: look at what is on the handheld, and plan it again.");
    }

    private async Task<bool> EndsInTimeAsync(Copy copy, CancellationToken ct)
    {
        try
        {
            await copy.Task.WaitAsync(patience, time, ct);
        }
        catch (Exception) when (copy.Task.IsCompleted)
        {
            // How it ended is for whoever takes the outcome.
        }
        catch (TimeoutException)
        {
            return false;
        }

        return true;
    }

    /// <summary>One copy, and the progress it reports to whichever call is waiting for it.</summary>
    private sealed class Copy(string id) : IProgress<TransferProgress>
    {
        private readonly Lock _gate = new();
        private readonly CancellationTokenSource _stop = new();
        private IProgress<TransferProgress>? _listener;
        private TransferProgress? _last;

        public string Id => id;

        public Task<string> Task { get; private set; } = null!;

        public void Start(Func<IProgress<TransferProgress>, CancellationToken, Task<string>> work) =>
            Task = System.Threading.Tasks.Task.Run(() => work(this, _stop.Token));

        public void Stop() => _stop.Cancel();

        public void Listen(IProgress<TransferProgress>? listener)
        {
            lock (_gate) _listener = listener;
        }

        // Under the lock, so that nothing is passed on once a call has stopped listening.
        public void Report(TransferProgress value)
        {
            lock (_gate)
            {
                _last = value;
                _listener?.Report(value);
            }
        }

        public string SoFar()
        {
            lock (_gate)
                return _last is { Total: > 0 } last
                    ? $"{last.Done * 100 / last.Total}%: {last.Message}"
                    : "getting ready";
        }

        public string Unfinished() => _stop.IsCancellationRequested
            ? $"Not finished: it was asked to stop, and is still at {SoFar()}. A half-copied file takes a while to " +
              $"remove, and files already being put in place are finished first. Call check_copy with id {id} until " +
              "it says how it ended."
            : $"Not finished, and nothing is wrong: the copy goes on by itself. So far {SoFar()}. Call check_copy " +
              $"with id {id} until it says how it ended. Until then do not unplug the cable or quit Claude.";

        // Every stop that is heeded comes before anything on the handheld is replaced or removed.
        public async Task<string> OutcomeAsync() => Task.IsCanceled && _stop.IsCancellationRequested
            ? "Stopped before it was finished. Nothing on the handheld was changed."
            : await Task;
    }
}
