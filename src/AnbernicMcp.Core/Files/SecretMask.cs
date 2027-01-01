using System.Text;
using System.Text.RegularExpressions;

namespace AnbernicMcp.Files;

/// <summary>Keeps passwords and tokens out of edits and the diffs that show them.</summary>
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

    public static string Mask(string text) => Cover(text, _ => Placeholder);

    /// <summary>
    /// The text with each secret swapped for a numbered marker, so that it can be worked on without its secrets
    /// having any say in the result. The text must not contain the character U+0000.
    /// </summary>
    public static string Hide(string text, out IReadOnlyList<string> hidden)
    {
        var values = new List<string>();
        hidden = values;
        return Cover(text, value =>
        {
            values.Add(value);
            return Marker(values.Count - 1);
        });
    }

    /// <summary>Puts the hidden values back, or null when a marker was removed, copied or moved.</summary>
    public static string? Restore(string text, IReadOnlyList<string> hidden)
    {
        var result = new StringBuilder();
        var from = 0;
        for (var number = 0; number < hidden.Count; number++)
        {
            var at = text.IndexOf(Marker(number), from, StringComparison.Ordinal);
            if (at < 0) return null;

            result.Append(text, from, at - from).Append(hidden[number]);
            from = at + Marker(number).Length;
        }

        result.Append(text, from, text.Length - from);
        // A marker left over would mean one was copied.
        return text.Count(c => c == '\0') == 2 * hidden.Count ? result.ToString() : null;
    }

    // Numbered with a private-use character, so that nothing typed as ordinary text is found inside a marker.
    private static string Marker(int number) => $"\0{(char)('\uE000' + number)}\0";

    private static string Cover(string text, Func<string, string> cover) => Secret().Replace(text, match =>
    {
        var rest = match.Groups["value"].Value;
        var value = Value(match);
        return match.Groups["head"].Value + cover(value) + rest[value.Length..];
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
