using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace AnbernicMcp.Usb;

/// <summary>What the handheld says of one file or folder when it is asked itself.</summary>
/// <param name="Bytes">Null for 4 GB or more, which takes another question.</param>
/// <param name="Modified">On the handheld's clock, or null when it tells none.</param>
public sealed record MtpObject(string Name, long? Bytes, DateTime? Modified);

/// <summary>
/// Windows remembers what it first saw of a file, so the server puts some requests to the handheld itself. This is
/// what their answers hold, as MTP lays them out.
/// </summary>
public static class MtpData
{
    /// <summary>The handheld's number for what Windows names "o1F", or "s10001" for a card.</summary>
    public static uint Handle(string windowsId) =>
        windowsId is ['o' or 's', _, ..] && uint.TryParse(
            windowsId.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new AnbernicException(ErrorKind.Unavailable,
                $"The USB cable: Windows names an object '{windowsId}', which is not understood.");

    public static MtpObject ObjectInfo(ReadOnlySpan<byte> data)
    {
        // What has a fixed length comes first, then the texts: the name, when it was made, when it was changed.
        const int Texts = 52;
        var bytes = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
        var rest = data[Texts..];
        var name = Text(ref rest);
        Text(ref rest);
        var modified = Text(ref rest);

        return new MtpObject(name, bytes == uint.MaxValue ? null : bytes,
            // A zone or a part of a second may follow.
            DateTime.TryParseExact(modified.AsSpan(0, Math.Min(modified.Length, 15)), "yyyyMMdd'T'HHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                ? time
                : null);
    }

    /// <summary>The free room, from what the handheld says of a card.</summary>
    public static long FreeBytes(ReadOnlySpan<byte> storageInfo) =>
        (long)BinaryPrimitives.ReadUInt64LittleEndian(storageInfo[14..]);

    /// <summary>
    /// Copies a file that is read a piece at a time, until a piece comes short: the file ends where the handheld says
    /// it does, not where a size remembered earlier would put it.
    /// </summary>
    /// <param name="read">The piece at a place in the file, of <paramref name="asked"/> bytes at most.</param>
    public static void CopyToEnd(Func<long, byte[]> read, int asked, Stream destination)
    {
        long at = 0;
        byte[] piece;
        do
        {
            piece = read(at);
            destination.Write(piece);
            at += piece.Length;
        }
        while (piece.Length == asked);
    }

    // A count of characters, with the ending zero, then the characters.
    private static string Text(ref ReadOnlySpan<byte> data)
    {
        int count = data[0];
        var text = count == 0 ? "" : Encoding.Unicode.GetString(data.Slice(1, (count - 1) * 2));
        data = data[(1 + count * 2)..];
        return text;
    }
}
