namespace AnbernicMcp.Files;

/// <summary>A line diff for showing a change before it is made.</summary>
public static class TextDiff
{
    private const int Context = 2;
    private const int MaxLines = 200;
    private const long MaxCompared = 4_000_000;

    public static IReadOnlyList<string> Unified(string before, string after)
    {
        var old = Lines(before);
        var fresh = Lines(after);
        var script = Script(old, fresh);

        var output = new List<string>();
        var shown = -1;
        for (var at = 0; at < script.Count; at++)
        {
            if (script[at].Kind == ' ') continue;

            var from = Math.Max(at - Context, shown + 1);
            if (shown < 0 || from > shown + 1) output.Add($"@@ line {script[from].Line} @@");
            var to = at;
            while (to + 1 < script.Count && script[to + 1].Kind != ' ') to++;
            var end = Math.Min(to + Context, script.Count - 1);

            // Stop the trailing context at the next change; that change prints from there.
            for (var after_ = to + 1; after_ <= end; after_++)
                if (script[after_].Kind != ' ') { end = after_ - 1; break; }

            for (var line = from; line <= end; line++)
                output.Add($"{script[line].Kind}{script[line].Text}");
            shown = end;
            at = end;
        }

        if (output.Count <= MaxLines) return output;
        return [.. output.Take(MaxLines), $"... {output.Count - MaxLines} more lines"];
    }

    private static string[] Lines(string text)
    {
        if (text.Length == 0) return [];
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>Every line of both texts, marked ' ' (kept), '-' (removed) or '+' (added).</summary>
    private static List<(char Kind, string Text, int Line)> Script(string[] old, string[] fresh)
    {
        var start = 0;
        while (start < old.Length && start < fresh.Length && old[start] == fresh[start]) start++;
        var end = 0;
        while (end < old.Length - start && end < fresh.Length - start && old[^(end + 1)] == fresh[^(end + 1)]) end++;

        var script = new List<(char, string, int)>();
        for (var i = 0; i < start; i++) script.Add((' ', old[i], i + 1));

        var removed = old[start..(old.Length - end)];
        var added = fresh[start..(fresh.Length - end)];
        if ((long)removed.Length * added.Length > MaxCompared)
        {
            // Too much changed to line up: show it as one block out and one block in.
            for (var i = 0; i < removed.Length; i++) script.Add(('-', removed[i], start + i + 1));
            for (var i = 0; i < added.Length; i++) script.Add(('+', added[i], start + i + 1));
        }
        else
        {
            // Longest common subsequence, filled from the end so the script reads forwards.
            var common = new int[removed.Length + 1, added.Length + 1];
            for (var i = removed.Length - 1; i >= 0; i--)
                for (var j = added.Length - 1; j >= 0; j--)
                    common[i, j] = removed[i] == added[j]
                        ? common[i + 1, j + 1] + 1
                        : Math.Max(common[i + 1, j], common[i, j + 1]);

            for (int i = 0, j = 0; i < removed.Length || j < added.Length;)
                if (i < removed.Length && j < added.Length && removed[i] == added[j])
                {
                    script.Add((' ', removed[i], start + i + 1));
                    i++;
                    j++;
                }
                else if (i < removed.Length && (j == added.Length || common[i + 1, j] >= common[i, j + 1]))
                    script.Add(('-', removed[i], start + i++ + 1));
                else
                    script.Add(('+', added[j], start + j++ + 1));
        }

        for (var i = old.Length - end; i < old.Length; i++) script.Add((' ', old[i], i + 1));
        return script;
    }
}
