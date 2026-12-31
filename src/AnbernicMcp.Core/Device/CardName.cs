using System.Text;
using AnbernicMcp.Changes;

namespace AnbernicMcp.Device;

/// <summary>The name of one new file or folder on a card.</summary>
internal static class CardName
{
    /// <summary>Refuses what the card's file system cannot hold, or would hide.</summary>
    public static void Check(string name, string what)
    {
        if (name.Length == 0 || Encoding.UTF8.GetByteCount(name) > 255 ||
            name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            name.Any(char.IsControl) || name.StartsWith('.') || name.EndsWith('.') || name.EndsWith(' '))
            throw new AnbernicException(ErrorKind.Invalid,
                $"The {what} '{PendingChanges.Clamp(name)}' cannot be used on the card. It may not be " +
                "empty or very long, start with a dot, end with a dot or space, or contain \\ / : * ? \" < > |.");
    }
}
