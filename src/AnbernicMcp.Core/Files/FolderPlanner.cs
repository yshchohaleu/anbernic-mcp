using AnbernicMcp.Changes;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.Files;

/// <summary>Plans making an empty folder, with the ones missing above it.</summary>
public sealed class FolderPlanner(ICardReaders readers, Menus menus, PendingChanges changes)
{
    public async Task<PlannedChange> PlanAsync(string root, string path, CancellationToken ct)
    {
        var asked = DevicePath.Of(root, path.TrimEnd('/'));
        asked.EnsureWritable();
        await using var reader = await readers.OpenAsync(ct);
        var missing = await MissingAsync(reader, asked, ct);
        var folder = missing[^1];

        return await changes.AddAsync(
            $"Create folder {folder}",
            [
                .. missing.Select(made => $"create folder {made}"),
                .. missing.Where(made => made.IsMainFolder)
                    .Select(made => $"plan_remove will not remove {made}: it would have to be deleted by hand"),
                .. await menus.PlanNotesAsync(reader.OverUsb, ct),
            ],
            missing,
            reader.OverUsb,
            verify: async (context, token) =>
            {
                if (!(await MissingAsync(context.Reader, folder, token)).SequenceEqual(missing))
                    throw new AnbernicException(ErrorKind.Refused,
                        $"What is on the way to {folder} has changed since the folder was planned. Plan it again.");
                await menus.EnsureAsync(context, token);
            },
            apply: async (context, token) =>
            {
                // Once it is asked for, giving up could not be told from nothing having happened.
                token.ThrowIfCancellationRequested();
                await context.Writer.CreateFolderAsync(folder, CancellationToken.None);
                return $"Created {folder}.";
            },
            ct: ct);
    }

    /// <summary>
    /// The folders to make, the outermost first, under the names the card has for what is there already. Throws when
    /// there is nothing to make, or something else is in the way.
    /// </summary>
    private static async Task<IReadOnlyList<DevicePath>> MissingAsync(
        ICardReader reader, DevicePath wanted, CancellationToken ct)
    {
        var path = DevicePath.Of(wanted.Root);
        if (await reader.CountAsync(path, ct) is null)
            throw new AnbernicException(ErrorKind.NotFound,
                $"The storage {wanted.Root} is not available on the handheld.");

        var missing = new List<DevicePath>();
        foreach (var name in wanted.Relative.Split('/'))
        {
            // Nothing is inside a folder that is not there.
            if (missing.Count == 0 && await reader.FindAsync(path.Combine(name), ct) is { } there)
            {
                path = path.Combine(there.Name);
                if (!there.IsDirectory) throw new AnbernicException(ErrorKind.Refused, $"{path} is a file.");
                continue;
            }

            if (wanted.IsCard) CardName.Check(name, "folder name");
            path = path.Combine(name);
            missing.Add(path);
        }

        return missing.Count > 0
            ? missing
            : throw new AnbernicException(ErrorKind.Refused, $"{path} is already there.");
    }
}
