namespace AnbernicMcp;

/// <summary>How this PC tells its files apart.</summary>
internal static class PcPaths
{
    /// <summary>Windows takes two spellings of a name for one file; Linux does not.</summary>
    public static readonly StringComparer Comparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}
