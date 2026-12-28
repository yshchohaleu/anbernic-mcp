using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AnbernicMcp.Changes;

public sealed record TransferProgress(long Done, long Total, string Message);

public sealed record ApplyContext(string ChangeId, IProgress<TransferProgress>? Progress);

public sealed record PlannedChange(string Id, string Summary, IReadOnlyList<string> Details, DateTimeOffset ExpiresAt);

/// <summary>
/// The changes that have been planned and shown but not made. Making one is the only way anything is written to
/// the handheld, and it needs the same summary back, so that what is approved is what was planned.
/// </summary>
public sealed class PendingChanges(TimeProvider time, Func<CancellationToken, Task> ensureUnlocked)
{
    private const int SummaryLength = 200;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Entry> _changes = new();
    private readonly SemaphoreSlim _applying = new(1, 1);

    private sealed class Entry(
        PlannedChange change,
        Func<CancellationToken, Task> verify,
        Func<ApplyContext, CancellationToken, Task<string>> apply)
    {
        public PlannedChange Change { get; } = change;
        public Func<CancellationToken, Task> Verify { get; } = verify;
        public Func<ApplyContext, CancellationToken, Task<string>> Apply { get; } = apply;
        public bool Used { get; set; }
    }

    public PlannedChange Add(
        string summary,
        IReadOnlyList<string> details,
        Func<CancellationToken, Task> verify,
        Func<ApplyContext, CancellationToken, Task<string>> apply)
    {
        var id = RandomNumberGenerator.GetHexString(12, lowercase: true);
        var change = new PlannedChange(id, Clamp(summary), details, time.GetUtcNow() + Lifetime);
        _changes[id] = new Entry(change, verify, apply);
        return change;
    }

    public async Task<string> ApplyAsync(
        string changeId, string summary, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        if (!_applying.Wait(0, ct))
            throw new AnbernicException(ErrorKind.Busy,
                "Another change is being applied. Wait for it to finish, then call apply_change again.");
        try
        {
            if (!_changes.TryGetValue(changeId, out var entry))
                throw new AnbernicException(ErrorKind.NotFound,
                    $"There is no planned change '{changeId}'. Plan it again.");
            if (!string.Equals(summary, entry.Change.Summary, StringComparison.Ordinal))
                throw new AnbernicException(ErrorKind.Refused,
                    $"The summary does not match the plan. Pass it exactly as planned: {entry.Change.Summary}");
            if (time.GetUtcNow() > entry.Change.ExpiresAt)
                throw new AnbernicException(ErrorKind.Refused,
                    "This change was planned more than 15 minutes ago. Plan it again.");
            if (entry.Used)
                throw new AnbernicException(ErrorKind.Refused,
                    "This change has already been applied. Plan it again if something is still missing.");

            await ensureUnlocked(ct);
            await entry.Verify(ct);

            // From here on the handheld may have been written to, so the same plan is never run again.
            entry.Used = true;
            return await entry.Apply(new ApplyContext(changeId, progress), ct);
        }
        finally
        {
            _applying.Release();
        }
    }

    /// <summary>One line of at most 200 characters, with nothing invisible in it.</summary>
    public static string Clamp(string summary)
    {
        var line = new StringBuilder(summary.Length);
        foreach (var rune in summary.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                line.Append(' ');
            else
                line.Append(rune.ToString());
        }

        var text = line.ToString().Trim();
        if (text.Length <= SummaryLength) return text;

        var cut = SummaryLength - 3;
        if (char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut] + "...";
    }
}
