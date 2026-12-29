using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Files;

/// <summary>Plans a change to a text file: what it will look like, shown before anything is written.</summary>
public sealed class EditPlanner(ICardReaders readers, Menus menus, PendingChanges changes)
{
    private const int MaxBytes = 1024 * 1024;
    private static readonly byte[] ByteOrderMark = [0xEF, 0xBB, 0xBF];
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public async Task<PlannedChange> PlanAsync(
        DevicePath file, IReadOnlyList<Replacement> replacements, CancellationToken ct)
    {
        file.EnsureWritable();
        await using var reader = await readers.OpenAsync(ct);
        var (path, bytes) = await ReadAsync(reader, file, ct);

        var marked = bytes is not null && bytes.AsSpan().StartsWith(ByteOrderMark);
        var before = bytes is null ? "" : Decode(path, marked ? bytes[ByteOrderMark.Length..] : bytes);
        var after = Edit(before, replacements);
        if (after == before && bytes is not null)
            throw new AnbernicException(ErrorKind.Invalid, "These replacements change nothing.");

        byte[] content = [.. marked ? ByteOrderMark : [], .. StrictUtf8.GetBytes(after)];
        var count = replacements.Count == 1 ? "1 replacement" : $"{replacements.Count} replacements";

        return await changes.AddAsync(
            $"{(bytes is null ? "Create" : "Edit")} {path}: {count}",
            [
                .. TextDiff.Unified(SecretMask.Mask(before), SecretMask.Mask(after)),
                .. await menus.PlanNotesAsync(reader.OverUsb, ct),
            ],
            [path],
            reader.OverUsb,
            verify: async (context, token) =>
            {
                var (_, now) = await ReadAsync(context.Reader, path, token);
                if (!(now is null ? bytes is null : bytes is not null && now.AsSpan().SequenceEqual(bytes)))
                    throw new AnbernicException(ErrorKind.Refused,
                        $"{path} has changed since the edit was planned. Plan it again.");
                await menus.EnsureAsync(context, token);
            },
            apply: async (context, token) =>
            {
                await context.Writer.ReplaceAsync(path, content, token);
                return $"Saved {path}.";
            },
            ct: ct);
    }

    /// <summary>Applies the replacements without letting them touch, or probe for, a hidden value.</summary>
    private static string Edit(string before, IReadOnlyList<Replacement> replacements)
    {
        var secrets = SecretMask.Secrets(before);
        if (replacements.Any(r => r.Find?.Contains(SecretMask.Placeholder) == true))
            throw TouchesSecret();
        if (replacements.Any(r => r.Find?.Contains('\0') == true || r.Replace?.Contains('\0') == true))
            throw new AnbernicException(ErrorKind.Invalid, "Text cannot contain the character U+0000.");

        // The replacements work on the text with its secrets taken out, so that whether they succeed says
        // nothing about what is hidden.
        var shown = SecretMask.Hide(before, out var hidden);
        string edited;
        try
        {
            edited = TextEdit.Apply(shown, replacements);
        }
        catch (AnbernicException) when (replacements.Any(r =>
                   secrets.Any(secret => r.Find?.Contains(secret.Key, StringComparison.OrdinalIgnoreCase) == true)))
        {
            throw TouchesSecret();
        }

        var after = SecretMask.Restore(edited, hidden) ?? throw TouchesSecret();
        if (!secrets.SequenceEqual(SecretMask.Secrets(after))) throw TouchesSecret();
        return after;
    }

    private static AnbernicException TouchesSecret() => new(ErrorKind.Refused,
        "That replacement touches a password or token, which cannot be changed from here. " +
        "Change it on the handheld.");

    /// <summary>The file under the name it has on the card, and its bytes, or null when there is none.</summary>
    private static async Task<(DevicePath Path, byte[]? Bytes)> ReadAsync(
        ICardReader reader, DevicePath file, CancellationToken ct)
    {
        if (await reader.FindAsync(file, ct) is not { } entry) return (file, null);

        var path = file.Parent!.Combine(entry.Name);
        if (entry.IsDirectory)
            throw new AnbernicException(ErrorKind.Invalid, $"{path} is a folder.");
        if (entry.Bytes > MaxBytes)
            throw new AnbernicException(ErrorKind.Invalid, $"{path} is over 1 MB, too large to edit.");

        var content = new MemoryStream();
        await reader.DownloadAsync(path, content, ct);
        return (path, content.ToArray());
    }

    private static string Decode(DevicePath file, byte[] bytes)
    {
        try
        {
            var text = StrictUtf8.GetString(bytes);
            if (!text.Contains('\0')) return text;
        }
        catch (DecoderFallbackException)
        {
            // Said below, with the same words as for a binary file.
        }

        throw new AnbernicException(ErrorKind.Invalid,
            $"{file} is not UTF-8 text, so it cannot be edited without damaging it.");
    }
}
