namespace AnbernicMcp.Changes;

/// <summary>
/// The name a file is copied under over USB until it has arrived whole. The only names starting with a dot that
/// the server writes, so what a cut-off copy left is safe to remove.
/// </summary>
public static class PartFile
{
    private const string Start = ".anbernic-";
    private const string End = ".part";

    public static string Name(string changeId, int number) => $"{Start}{changeId}-{number}{End}";

    public static bool Is(string name) =>
        name.StartsWith(Start, StringComparison.Ordinal) && name.EndsWith(End, StringComparison.Ordinal);
}
