using AnbernicMcp.Dashboard;

namespace AnbernicMcp.Reading;

/// <summary>Whether a check could be made over Wi-Fi and, if it was, why it says no.</summary>
public sealed record Answer(bool Asked, string? No);

/// <summary>Asks the dashboard for a second opinion, without ever holding up what the cable does.</summary>
public sealed class WifiCheck(DashboardClient client, TimeProvider time)
{
    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SilentFor = TimeSpan.FromSeconds(30);

    // When the dashboard last gave no answer, as a timestamp, or -1.
    private long _silentAt = -1;

    public async Task<bool> AnswersAsync(CancellationToken ct)
    {
        var silentAt = Interlocked.Read(ref _silentAt);
        if (silentAt >= 0 && time.GetElapsedTime(silentAt) < SilentFor) return false;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(AnswerWithin);
        try
        {
            await client.GetAuthAsync(limit.Token);
            Interlocked.Exchange(ref _silentAt, -1);
            return true;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _silentAt, time.GetTimestamp());
            return false;
        }
    }

    /// <param name="question">Why not, or null when there is nothing against it.</param>
    public async Task<Answer> AskAsync(Func<CancellationToken, Task<string?>> question, CancellationToken ct)
    {
        if (!await AnswersAsync(ct)) return new Answer(false, null);

        // The dashboard can answer once and then stop, so each question has its time as the first did.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(AnswerWithin);
        try
        {
            return new Answer(true, await question(limit.Token));
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (limit.IsCancellationRequested || e is AnbernicException { Kind: ErrorKind.Unreachable })
                Interlocked.Exchange(ref _silentAt, time.GetTimestamp());

            // Whatever went wrong, it is not the handheld saying no.
            return new Answer(false, null);
        }
    }
}
