namespace AnbernicMcp.Usb;

/// <summary>
/// The library leaves out what it fails to read of a folder and says nothing, so a folder is listed until two reads in
/// a row name the same things. What fails every time stays unseen.
/// </summary>
public static class SteadyListing
{
    private const int MostReads = 4;

    public static async Task<IReadOnlyList<UsbEntry>?> ReadAsync(
        string folder, Func<Task<IReadOnlyList<UsbEntry>?>> list)
    {
        var before = await list();
        for (var reads = 1; reads < MostReads; reads++)
        {
            var now = await list();
            if (Same(before, now)) return now;
            before = now;
        }

        throw new AnbernicException(ErrorKind.Unavailable,
            $"The USB cable: {folder} was listed differently each time.");
    }

    // By name and kind: a file being written changes its size between two reads.
    private static bool Same(IReadOnlyList<UsbEntry>? first, IReadOnlyList<UsbEntry>? second)
    {
        if (first is null || second is null) return first is null && second is null;

        return Names(first).SequenceEqual(Names(second));

        static IEnumerable<(string, bool)> Names(IReadOnlyList<UsbEntry> entries) =>
            entries.Select(entry => (entry.Name, entry.IsDirectory))
                .OrderBy(entry => entry.Name, StringComparer.Ordinal);
    }
}
