using System.Text.RegularExpressions;

namespace AnbernicMcp.Files;

/// <summary>Keeps passwords and tokens out of what Claude is shown.</summary>
public static partial class SecretMask
{
    public const string Placeholder = "********";

    // A key containing password, token or secret (or called exactly pass or psk, as the Wi-Fi profiles on the
    // card do), then = or :, then its value: a quoted string that is not empty, or else the rest of the line.
    // Each run of word characters is tried once and taken whole, so a very long line does not stall it.
    [GeneratedRegex(
        """(?<![\w.\-])(?<head>(?<key>(?=[\w.\-]*?(?:password|token|secret))(?>[\w.\-]+)|(?:pass|psk)(?![\w.\-]))["']?[ \t]*[=:][ \t]*)""" +
        """(?!""|'')""" +
        """(?<value>"(?:[^"\\\r\n]|\\.)+"(?=[ \t]*(?:[,}\];#]|\r?$))|'[^'\r\n]+'(?=[ \t]*(?:[,}\];#]|\r?$))|[^\s,][^\r\n]*)""",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Secret();

    public static string Mask(string text) => Secret().Replace(text, match =>
    {
        var rest = match.Groups["value"].Value;
        return match.Groups["head"].Value + Placeholder + rest[Value(match).Length..];
    });

    public static IReadOnlyList<(string Key, string Value)> Secrets(string text) =>
        [.. Secret().Matches(text).Select(match => (match.Groups["key"].Value, Value(match)))];

    /// <summary>The value without the comma and spaces that may follow it on its line.</summary>
    private static string Value(Match match)
    {
        var value = match.Groups["value"].Value.TrimEnd();
        return value.EndsWith(',') ? value[..^1].TrimEnd() : value;
    }
}
