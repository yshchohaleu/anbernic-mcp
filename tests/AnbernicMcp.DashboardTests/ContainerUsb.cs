using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Usb;

namespace AnbernicMcp.DashboardTests;

/// <summary>
/// The handheld on the cable, acting on the container's cards, so that the dashboard sees what it does. It refuses
/// what the real one refuses, and leaves behind what the real one leaves.
/// </summary>
internal sealed class ContainerUsb(DashboardFixture dashboard) : IUsbHandheld
{
    // Half files: on the card, but the handheld neither lists nor deletes them until something is sent over them.
    private readonly HashSet<string> _unseen = new(StringComparer.OrdinalIgnoreCase);

    public bool Plugged { get; set; } = true;

    public string Manufacturer { get; set; } = "MustardOS";

    public string Model { get; set; } = "RG40XX-H";

    public long CapacityOffset { get; set; }

    public bool OpenFails { get; set; }

    /// <summary>Called as an operation starts: list, create, send, rename or delete.</summary>
    public Action<string, DevicePath>? Before { get; set; }

    /// <summary>Something that happens on the handheld as a file is being deleted.</summary>
    public Func<string, DevicePath, Task>? Meanwhile { get; set; }

    /// <summary>What arrives of what was sent.</summary>
    public Func<byte[], byte[]> Sent { get; set; } = bytes => bytes;

    public Func<DevicePath, IReadOnlyList<UsbEntry>, IReadOnlyList<UsbEntry>> Listed { get; set; } =
        (_, entries) => entries;

    public List<string> Log { get; } = [];

    /// <summary>Makes a file on the card one that the handheld does not see, as after a copy that was stopped.</summary>
    public void Lose(DevicePath file) => _unseen.Add(file.ToString());

    public async Task<IUsbCards?> OpenAsync(CancellationToken ct)
    {
        if (OpenFails) throw new AnbernicException(ErrorKind.Unavailable, "The USB cable: it would not open.");
        if (!Plugged) return null;

        using var client = new DashboardClient(dashboard.BaseUrl);
        var capacities = new Dictionary<string, long>();
        foreach (var card in new[] { "mmc", "sdcard" })
            if (await client.BrowseAsync(DevicePath.Of(card), ct) is { } listing)
                capacities[card] = listing.TotalBytes + CapacityOffset;
        return new Connection(this, capacities);
    }

    private sealed record Found(string Path, bool IsDirectory, long Bytes);

    private sealed class Connection(ContainerUsb usb, Dictionary<string, long> capacities) : IUsbCards
    {
        public string Manufacturer => usb.Manufacturer;

        public string Model => usb.Model;

        public long? Capacity(string card) => capacities.TryGetValue(card, out var bytes) ? bytes : null;

        public async Task<IReadOnlyList<UsbEntry>?> ListAsync(DevicePath folder, CancellationToken ct)
        {
            usb.Before?.Invoke("list", folder);
            var tree = await TreeAsync(folder.Root);
            var here = Find(tree, folder.Relative);
            if (folder.Relative.Length > 0 && here is not { IsDirectory: true }) return null;

            var prefix = folder.Relative.Length == 0 ? "" : here!.Path + "/";
            return usb.Listed(folder,
            [
                .. tree
                    .Where(item => item.Path.StartsWith(prefix, StringComparison.Ordinal) &&
                                   !item.Path[prefix.Length..].Contains('/') &&
                                   !usb._unseen.Contains($"{folder.Root}/{item.Path}"))
                    .Select(item => new UsbEntry(item.Path[prefix.Length..], item.IsDirectory, item.Bytes)),
            ]);
        }

        public async Task CreateFolderAsync(DevicePath folder, CancellationToken ct)
        {
            usb.Before?.Invoke("create", folder);
            var tree = await TreeAsync(folder.Root);
            if (Find(tree, folder.Relative) is not null) throw Refused($"{folder} is already there.");

            await usb.Run($"mkdir {Quote(Target(tree, folder))}");
            usb.Log.Add($"create {folder}");
        }

        public async Task SendAsync(
            DevicePath file, Stream content, long length, IProgress<long>? sent, CancellationToken ct)
        {
            var tree = await TreeAsync(file.Root);
            var there = Find(tree, file.Relative);
            if (there is not null && !usb._unseen.Contains($"{file.Root}/{there.Path}"))
                throw Refused($"{file} is already there.");

            var target = there is null ? Target(tree, file) : $"{Mount(file.Root)}/{there.Path}";
            var bytes = new MemoryStream();
            await content.CopyToAsync(bytes, CancellationToken.None);
            try
            {
                usb.Before?.Invoke("send", file);
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                // Cut off: half of it stays, out of the handheld's sight.
                await usb.Write(target, bytes.ToArray()[..(int)(bytes.Length / 2)]);
                usb._unseen.Add(file.ToString());
                throw;
            }

            await usb.Write(target, usb.Sent(bytes.ToArray()));
            usb._unseen.Remove(file.ToString());
            sent?.Report(length);
            usb.Log.Add($"send {file}");
        }

        public async Task RenameAsync(DevicePath item, string newName, CancellationToken ct)
        {
            usb.Before?.Invoke("rename", item);
            var tree = await TreeAsync(item.Root);
            var there = Seen(tree, item) ?? throw Refused($"{item} is not there.");
            var renamed = item.Parent!.Combine(newName);
            // The real one overwrites and leaves a ghost. Asking for that is a fault in the server.
            if (Find(tree, renamed.Relative) is { } taken && taken.Path != there.Path)
                throw new InvalidOperationException($"Renamed onto {renamed}.");

            var folder = there.Path.Contains('/') ? there.Path[..(there.Path.LastIndexOf('/') + 1)] : "";
            await usb.Run($"mv {Quote($"{Mount(item.Root)}/{there.Path}")} {Quote($"{Mount(item.Root)}/{folder}{newName}")}");
            usb.Log.Add($"rename {item} {newName}");
        }

        public async Task DeleteFileAsync(DevicePath file, CancellationToken ct)
        {
            usb.Before?.Invoke("delete", file);
            if (usb.Meanwhile is { } meanwhile) await meanwhile("delete", file);
            var tree = await TreeAsync(file.Root);
            if (Seen(tree, file) is not { } there) return;
            if (there.IsDirectory) throw Refused($"{file} is a folder.");

            await usb.Run($"rm {Quote($"{Mount(file.Root)}/{there.Path}")}");
            usb.Log.Add($"delete {file}");
        }

        public async Task DeleteEmptyFolderAsync(DevicePath folder, CancellationToken ct)
        {
            usb.Before?.Invoke("delete", folder);
            var tree = await TreeAsync(folder.Root);
            if (Find(tree, folder.Relative) is not { } there) return;
            if (tree.Any(item => item.Path.StartsWith(there.Path + "/", StringComparison.Ordinal)))
                throw Refused($"{folder} is not empty.");

            await usb.Run($"rmdir {Quote($"{Mount(folder.Root)}/{there.Path}")}");
            usb.Log.Add($"delete {folder}");
        }

        public async Task DeleteStagingAsync(DevicePath folder, CancellationToken ct)
        {
            if (folder.Relative != "MUOS/anbernic-staging")
                throw new InvalidOperationException($"Deleted {folder} with its contents.");

            var tree = await TreeAsync(folder.Root);
            if (Find(tree, folder.Relative) is not { } there) return;
            await usb.Run($"rm -r {Quote($"{Mount(folder.Root)}/{there.Path}")}");
            usb.Log.Add($"delete {folder}");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private async Task<List<Found>> TreeAsync(string card)
        {
            var output = await usb.Run($"find {Mount(card)} -mindepth 1 -printf '%y\\t%s\\t%P\\n'");
            return
            [
                .. output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Split('\t', 3))
                    .Select(part => new Found(part[2], part[0] == "d", long.Parse(part[1]))),
            ];
        }

        // Names are matched ignoring case, as the card does.
        private static Found? Find(List<Found> tree, string relative) =>
            tree.FirstOrDefault(item => item.Path.Equals(relative, StringComparison.OrdinalIgnoreCase));

        private Found? Seen(List<Found> tree, DevicePath path) =>
            Find(tree, path.Relative) is { } there && !usb._unseen.Contains($"{path.Root}/{there.Path}") ? there : null;

        /// <summary>Where a new item goes: its name, in the folder as the card spells it.</summary>
        private static string Target(List<Found> tree, DevicePath path)
        {
            var parent = path.Parent!;
            if (parent.Relative.Length == 0) return $"{Mount(path.Root)}/{path.Name}";

            var folder = Find(tree, parent.Relative) is { IsDirectory: true } found
                ? found.Path
                : throw Refused($"{parent} is not there.");
            return $"{Mount(path.Root)}/{folder}/{path.Name}";
        }

        private static string Mount(string card) =>
            card is "mmc" or "sdcard" ? $"/mnt/{card}" : throw Refused($"The cable does not reach {card}.");

        private static AnbernicException Refused(string why) => new(ErrorKind.Unavailable, $"The USB cable: {why}");
    }

    private Task<string> Run(string shell) => dashboard.ExecAsync(shell);

    private Task Write(string path, byte[] content) => dashboard.WriteFileAsync(path, content);

    private static string Quote(string value) => $"'{value.Replace("'", "'\\''")}'";
}
