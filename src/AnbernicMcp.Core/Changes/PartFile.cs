using AnbernicMcp.Device;

namespace AnbernicMcp.Changes;

/// <summary>
/// The names starting with a dot that the server writes: a file arriving over USB, under its part name until it has
/// arrived whole, and one set aside while its replacement takes its name. Only what arrived is ever cleared away: a
/// file set aside goes only right after its replacement is in place, for it may be the only whole one on the card.
/// </summary>
public static class PartFile
{
    private const string Start = ".anbernic-";
    private const string End = ".part";
    private const string Old = ".old";
    // The cable takes a path of 255 characters at most, written as \SD1\folder\name.
    private const int LongestPath = 255;

    public static string Name(string changeId, int number) => $"{Start}{changeId}-{number}{End}";

    public static bool Is(string name) =>
        name.StartsWith(Start, StringComparison.Ordinal) && name.EndsWith(End, StringComparison.Ordinal);

    /// <summary>
    /// Where a file is set aside, in its own folder. The name keeps the file's own, so that it can be told what it
    /// was, cut as far as the cable's longest path asks.
    /// </summary>
    public static DevicePath Aside(DevicePath file, string changeId, int number)
    {
        var folder = file.Parent!;
        var start = $"{Start}{changeId}-{number}";
        var room = LongestPath - @"\SD1\".Length - (folder.Relative.Length == 0 ? 0 : folder.Relative.Length + 1) -
                   start.Length - "-".Length - Old.Length;
        var name = file.Name;
        if (name.Length > room)
        {
            var cut = Math.Max(room, 0);
            if (cut > 0 && char.IsHighSurrogate(name[cut - 1])) cut--;
            name = name[..cut];
        }

        return folder.Combine(name.Length == 0 ? start + Old : $"{start}-{name}{Old}");
    }

    public static bool IsAside(string name) =>
        name.StartsWith(Start, StringComparison.Ordinal) && name.EndsWith(Old, StringComparison.Ordinal);
}
