using System.Text;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Files;

public sealed record TextFile(string Text, long TotalBytes, bool Truncated);

/// <summary>Reads text files and log tails from the handheld, with secrets hidden.</summary>
public sealed class FileReader(ICardReaders readers)
{
    public const int MaxBytes = 102400;

    public async Task<TextFile> ReadAsync(DevicePath file, int? tailLines, CancellationToken ct)
    {
        if (tailLines < 1)
            throw new AnbernicException(ErrorKind.Invalid, "tail_lines must be 1 or more.");

        await using var reader = await readers.OpenAsync(ct);
        var entry = await reader.FindAsync(file, ct)
            ?? throw new AnbernicException(ErrorKind.NotFound, $"There is no file {file} on the handheld.");
        if (entry.IsDirectory)
            throw new AnbernicException(ErrorKind.Invalid, $"{file} is a folder. Use list_files.");

        var truncated = entry.Bytes > MaxBytes;
        var bytes = tailLines is null
            ? await reader.ReadStartAsync(file, MaxBytes, ct)
            : await reader.ReadTailAsync(file, MaxBytes, ct);

        if (bytes.Contains((byte)0))
            throw new AnbernicException(ErrorKind.Invalid, $"{file} is not a text file.");

        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        if (tailLines is { } wanted)
        {
            // A window that starts inside a line may start inside a secret, past the key that would mask it.
            if (truncated) text = text[(text.IndexOf('\n') is var end and >= 0 ? end + 1 : text.Length)..];
            text = LastLines(text, wanted);
        }

        return new TextFile(SecretMask.Mask(text), entry.Bytes, truncated);
    }

    private static string LastLines(string text, int count)
    {
        var at = text.EndsWith('\n') ? text.Length - 1 : text.Length;
        for (var found = 0; found < count; found++)
        {
            at = at > 0 ? text.LastIndexOf('\n', at - 1) : -1;
            if (at < 0) return text;
        }

        return text[(at + 1)..];
    }
}
