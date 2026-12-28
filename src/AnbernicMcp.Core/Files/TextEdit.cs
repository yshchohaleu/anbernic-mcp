namespace AnbernicMcp.Files;

public sealed record Replacement(string Find, string Replace);

/// <summary>Exact text replacements, so that an edit cannot rewrite more than it names.</summary>
public static class TextEdit
{
    public static string Apply(string text, IReadOnlyList<Replacement> replacements)
    {
        if (replacements.Count == 0)
            throw Invalid("Give at least one replacement.");

        // Line endings in what is asked for are matched to the file's, and lines not edited are left alone.
        var newline = text.Contains("\r\n", StringComparison.Ordinal) && !HasBareNewline(text) ? "\r\n" : "\n";

        for (var number = 1; number <= replacements.Count; number++)
        {
            var (find, replace) = replacements[number - 1];
            find = WithNewlines(find ?? "", newline);
            replace = WithNewlines(replace ?? "", newline);

            if (find.Length == 0)
            {
                if (text.Length > 0)
                    throw Invalid($"Replacement {number} has an empty find, which only creates a new file.");
                text = replace;
                continue;
            }

            var at = text.IndexOf(find, StringComparison.Ordinal);
            if (at < 0)
                throw Invalid($"The find text of replacement {number} is not in the file. Read the file again.");
            if (text.IndexOf(find, at + 1, StringComparison.Ordinal) >= 0)
                throw Invalid($"The find text of replacement {number} is in the file more than once. " +
                              "Include more of the surrounding text.");

            text = string.Concat(text.AsSpan(0, at), replace, text.AsSpan(at + find.Length));
        }

        return text;
    }

    private static bool HasBareNewline(string text)
    {
        for (var at = text.IndexOf('\n'); at >= 0; at = text.IndexOf('\n', at + 1))
            if (at == 0 || text[at - 1] != '\r') return true;
        return false;
    }

    private static string WithNewlines(string value, string newline) =>
        value.Replace("\r\n", "\n").Replace("\n", newline);

    private static AnbernicException Invalid(string message) => new(ErrorKind.Invalid, message);
}
