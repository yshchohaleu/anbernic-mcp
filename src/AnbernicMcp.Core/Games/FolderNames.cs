namespace AnbernicMcp.Games;

public static class FolderNames
{
    /// <summary>How the handheld compares folder names: lower case, ignoring spaces, '-', '_' and '+'.</summary>
    public static string Normalize(string name) =>
        string.Concat(name.Where(c => c is not (' ' or '-' or '_' or '+'))).ToLowerInvariant();
}
