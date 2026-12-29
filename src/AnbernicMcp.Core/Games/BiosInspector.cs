using System.Security.Cryptography;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Games;

public enum BiosState { Correct, WrongHash, Missing, PresentNoHash }

public sealed record BiosResult(string File, BiosState State);

/// <summary>Compares the BIOS files on the card with the list the handheld keeps. It never blocks anything.</summary>
public sealed class BiosInspector(CardLayout layout)
{
    public static BiosState Judge(string? expectedMd5, string? actualMd5) =>
        actualMd5 is null ? BiosState.Missing :
        string.IsNullOrEmpty(expectedMd5) ? BiosState.PresentNoHash :
        string.Equals(expectedMd5, actualMd5, StringComparison.OrdinalIgnoreCase) ? BiosState.Correct :
        BiosState.WrongHash;

    public async Task<IReadOnlyList<BiosResult>> CheckAsync(ICardReader reader, SystemInfo system, CancellationToken ct)
    {
        var folder = await layout.LocateAsync(reader, "bios", ct);
        var results = new List<BiosResult>();

        // A file can be listed several times with different hashes; any one of them makes it correct.
        foreach (var listed in system.Bios.GroupBy(bios => bios.File, StringComparer.OrdinalIgnoreCase))
        {
            var path = folder.Combine(listed.Key);
            string? actual = null;
            if (await reader.FindAsync(path, ct) is { IsDirectory: false } entry)
            {
                actual = "";
                if (listed.Any(bios => bios.Md5 is not null))
                {
                    var content = new MemoryStream();
                    await reader.DownloadAsync(path.Parent!.Combine(entry.Name), content, ct);
                    actual = Convert.ToHexStringLower(MD5.HashData(content.ToArray()));
                }
            }

            var states = listed.Select(bios => Judge(bios.Md5, actual)).ToList();
            results.Add(new BiosResult(listed.Key,
                states.Contains(BiosState.Correct) ? BiosState.Correct : states[0]));
        }

        return results;
    }
}
