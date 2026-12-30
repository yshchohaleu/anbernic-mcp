using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Changes;

public sealed record TransferProgress(long Done, long Total, string Message);

/// <summary>What a change is checked and made with: how it is written, and a reader of the kind it was planned with.
/// </summary>
public sealed record ApplyContext(
    string ChangeId, IProgress<TransferProgress>? Progress, IChangeWriter Writer, ICardReader Reader, bool OverUsb)
{
    /// <summary>What Wi-Fi was to be asked and could not be. It is said with the result.</summary>
    public ISet<string> NotChecked { get; } = new SortedSet<string>(StringComparer.Ordinal);
}

public sealed record PlannedChange(string Id, string Summary, IReadOnlyList<string> Details, DateTimeOffset ExpiresAt);

/// <summary>
/// The changes that have been planned and shown but not made. Making one is the only way anything is written to
/// the handheld, and it needs the same summary back, so that what is approved is what was planned.
/// </summary>
public sealed class PendingChanges(TimeProvider time, IChangeRouter router, ICardReaders readers)
{
    private const int SummaryLength = 200;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Entry> _changes = new();
    private readonly SemaphoreSlim _applying = new(1, 1);

    private sealed class Entry(
        PlannedChange change,
        IReadOnlyList<DevicePath> footprint,
        bool readOverUsb,
        Func<ApplyContext, CancellationToken, Task> verify,
        Func<ApplyContext, CancellationToken, Task<string>> apply)
    {
        public PlannedChange Change { get; } = change;
        public IReadOnlyList<DevicePath> Footprint { get; } = footprint;
        public bool ReadOverUsb { get; } = readOverUsb;
        public Func<ApplyContext, CancellationToken, Task> Verify { get; } = verify;
        public Func<ApplyContext, CancellationToken, Task<string>> Apply { get; } = apply;
        public bool Used { get; set; }
    }

    /// <param name="footprint">Every path the change writes or removes.</param>
    /// <param name="readOverUsb">Whether the plan was read over the cable.</param>
    public async Task<PlannedChange> AddAsync(
        string summary,
        IReadOnlyList<string> details,
        IReadOnlyList<DevicePath> footprint,
        bool readOverUsb,
        Func<ApplyContext, CancellationToken, Task> verify,
        Func<ApplyContext, CancellationToken, Task<string>> apply,
        CancellationToken ct)
    {
        // A reader on the cable reads what is off the cards through the dashboard, so such a plan is not tied to it.
        readOverUsb &= footprint.Any(path => path.Root is "mmc" or "sdcard");

        // Only to say what to expect: the way is chosen again when the change is applied.
        var route = await router.ChooseAsync(footprint, readOverUsb, ct);
        await route.Writer.DisposeAsync();
        var expected = route.OverUsb
            ? "expected way: USB cable, no code needed"
            : "expected way: Wi-Fi" + (route.WhyNotUsb is { } why ? $" (not over USB: {why})" : "");

        var id = RandomNumberGenerator.GetHexString(12, lowercase: true);
        var change = new PlannedChange(id, Clamp(summary), [.. details, expected], time.GetUtcNow() + Lifetime);
        _changes[id] = new Entry(change, footprint, readOverUsb, verify, apply);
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

            var route = await router.ChooseAsync(entry.Footprint, entry.ReadOverUsb, ct);
            await using var writer = route.Writer;
            var why = route.WhyNotUsb is { } reason ? $" Not over USB: {reason}." : "";
            try
            {
                await writer.EnsureReadyAsync(ct);
            }
            catch (AnbernicException e) when (e.Kind == ErrorKind.NeedsUnlock && why.Length > 0)
            {
                throw Saying(e, why);
            }

            await using var reader = await readers.OpenAsync(entry.ReadOverUsb, ct);
            var context = new ApplyContext(changeId, progress, writer, reader, route.OverUsb);
            await entry.Verify(context, ct);

            // From here on the handheld may have been written to, so the same plan is never run again.
            entry.Used = true;
            try
            {
                var result = await entry.Apply(context, ct);
                if (writer.WifiMissed) context.NotChecked.Add("that the files are as the cable showed them");
                var missed = context.NotChecked.Count == 0
                    ? ""
                    : $" Wi-Fi did not answer, so it was not checked {string.Join(" or ", context.NotChecked)}.";
                var left = writer.Leftovers.Count == 0
                    ? ""
                    : " Old copies that could not be removed are still on the card, and can be deleted by hand: " +
                      $"{string.Join(", ", writer.Leftovers)}.";
                return result + (route.OverUsb ? " Done over the USB cable." : " Done over Wi-Fi.") + why + missed +
                       left;
            }
            catch (AnbernicException e) when (route.OverUsb)
            {
                throw Saying(e, " It was being done over the USB cable.");
            }
        }
        finally
        {
            _applying.Release();
        }
    }

    private static AnbernicException Saying(AnbernicException e, string more) =>
        new(e.Kind, e.Message + more, e) { HttpStatus = e.HttpStatus };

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
