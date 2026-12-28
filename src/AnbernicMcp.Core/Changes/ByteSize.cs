namespace AnbernicMcp.Changes;

/// <summary>A size as a person reads it.</summary>
public static class ByteSize
{
    public static string Format(long bytes) => bytes switch
    {
        >= 1024 * 1024 * 1024 => FormattableString.Invariant($"{bytes / (1024d * 1024 * 1024):0.0} GB"),
        >= 1024 * 1024 => FormattableString.Invariant($"{bytes / (1024d * 1024):0.#} MB"),
        >= 1024 => FormattableString.Invariant($"{bytes / 1024d:0.#} KB"),
        _ => $"{bytes} B",
    };
}
