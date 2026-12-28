using System.Text.RegularExpressions;

namespace AnbernicMcp.Games;

/// <summary>The files that make up a disc game.</summary>
public static partial class DiscSet
{
    [GeneratedRegex("""^\s*FILE\s+(?:"(?<name>[^"\r\n]+)"|(?<name>\S+))\s+\S+[ \t]*\r?$""",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex CueFile();

    [GeneratedRegex("""^\s*\d+\s+\d+\s+\d+\s+\d+\s+(?:"(?<name>[^"\r\n]+)"|(?<name>\S+))\s+\d+[ \t]*\r?$""",
        RegexOptions.Multiline)]
    private static partial Regex GdiTrack();

    /// <summary>The track files a .cue or .gdi names, beside it. Other files have none.</summary>
    public static IReadOnlyList<string> TrackFiles(string file)
    {
        var extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension is not (".cue" or ".gdi")) return [];

        var names = (extension == ".cue" ? CueFile() : GdiTrack())
            .Matches(File.ReadAllText(file))
            .Select(match => match.Groups["name"].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0)
            throw new AnbernicException(ErrorKind.Invalid, $"{file} does not name any track files.");

        return
        [
            .. names.Select(name =>
            {
                // A cue or gdi is someone else's text: it may only bring in its neighbours.
                if (name.IndexOfAny(['/', '\\', ':']) >= 0 || name is "." or "..")
                    throw new AnbernicException(ErrorKind.Invalid,
                        $"{file} names '{name}', which is not a file beside it.");

                var track = Path.Combine(Path.GetDirectoryName(file)!, name);
                return System.IO.File.Exists(track)
                    ? track
                    : throw new AnbernicException(ErrorKind.NotFound, $"{file} needs '{name}', which is not there.");
            }),
        ];
    }

    /// <summary>What a playlist may list. Anything else given with a game belongs to it: patches, .sbi, .sub.</summary>
    private static readonly HashSet<string> DiscImages = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cue", ".gdi", ".ccd", ".mds", ".chd", ".iso", ".pbp", ".cdi", ".cso", ".bin", ".img",
        ".adf", ".dsk", ".d64", ".d88", ".fdi", ".hdm", ".xdf", ".fds", ".ipf", ".st", ".msa",
    };

    /// <summary>Which of the given files are discs of their own.</summary>
    public static IReadOnlyList<string> Discs(IReadOnlyList<string> files)
    {
        // An image named like a description beside it (g.ccd and g.img) is that disc's data.
        var described = files.Where(file => HasExtension(file, ".cue", ".gdi", ".ccd", ".mds"))
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return
        [
            .. files.Where(file => DiscImages.Contains(Path.GetExtension(file)) &&
                !(HasExtension(file, ".bin", ".img") && described.Contains(Path.GetFileNameWithoutExtension(file)))),
        ];
    }

    private static bool HasExtension(string file, params string[] extensions) =>
        extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase);

    /// <summary>The text of an .m3u for two or more discs, or null for one.</summary>
    public static string? Playlist(IReadOnlyList<string> discFileNames) =>
        discFileNames.Count < 2 ? null : string.Concat(discFileNames.Select(name => name + "\n"));
}
