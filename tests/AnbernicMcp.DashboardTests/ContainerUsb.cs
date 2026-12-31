using System.Globalization;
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

    /// <summary>Whether there is a card in SD2.</summary>
    public bool SecondCard { get; set; } = true;

    /// <summary>How many connections are open.</summary>
    public int Connections { get; private set; }

    /// <summary>Called as an operation starts: list, create, send, rename, delete or download.</summary>
    public Action<string, DevicePath>? Before { get; set; }

    /// <summary>Something that happens on the handheld as a file is being deleted.</summary>
    public Func<string, DevicePath, Task>? Meanwhile { get; set; }

    /// <summary>What arrives of what was sent.</summary>
    public Func<byte[], byte[]> Sent { get; set; } = bytes => bytes;

    /// <summary>What arrives of a file that is being downloaded, with nothing said about the rest.</summary>
    public Func<byte[], byte[]> Received { get; set; } = bytes => bytes;

    /// <summary>What the cable tells of a folder, and of one item when the handheld is asked about it.</summary>
    public Func<DevicePath, IReadOnlyList<UsbEntry>, IReadOnlyList<UsbEntry>> Listed { get; set; } =
        (_, entries) => entries;

    /// <summary>Called once an operation is done: throwing is a success reported as a failure.</summary>
    public Action<string, DevicePath>? After { get; set; }

    /// <summary>An operation the handheld takes, reports as done and does not do.</summary>
    public Func<string, DevicePath, bool>? Ignores { get; set; }

    /// <summary>
    /// A call that gets no answer. No other is made after it, and it happens only when <see cref="AnswerAsync"/> is
    /// called, as one stuck in the library does.
    /// </summary>
    public Func<string, DevicePath, bool>? Stuck { get; set; }

    private Func<Task>? _stuck;

    /// <summary>The items the handheld itself was asked about.</summary>
    public List<string> Asked { get; } = [];

    // As Windows does, the size and date of each file are remembered from when it is first listed, or from what was
    // sent, for as long as the handheld is on the cable: it does not say when one file is replaced by another. Only
    // what is asked of the handheld itself is as it is now.
    private readonly Dictionary<string, (long Bytes, DateTimeOffset Modified)> _remembered =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The stuck call is carried out at last.</summary>
    public async Task AnswerAsync()
    {
        var late = _stuck ?? throw new InvalidOperationException("No call is stuck.");
        _stuck = null;
        await late();
    }

    private void EnsureFree()
    {
        if (_stuck is not null)
            throw new AnbernicException(ErrorKind.Unavailable, "The USB cable is still busy.")
            {
                CableUnanswered = true,
            };
    }

    // The real library refuses a longer one, written as \SD1\folder\name.
    private static void EnsureFits(DevicePath path)
    {
        if (@"\SD1\".Length + path.Relative.Length > 255)
            throw new AnbernicException(ErrorKind.Unavailable, "The USB cable: path has more than 255 characters");
    }

    // How a file is renamed or something is deleted.
    private async Task Change(string operation, DevicePath path, Func<Task> act)
    {
        EnsureFree();
        EnsureFits(path);
        Before?.Invoke(operation, path);
        if (Stuck?.Invoke(operation, path) == true)
        {
            _stuck = act;
            throw new AnbernicException(ErrorKind.Unavailable,
                $"The USB cable: the handheld did not answer in time while asked to {operation} {path}.")
            {
                CableUnanswered = true,
            };
        }

        if (Ignores?.Invoke(operation, path) == true) return;

        await act();
        After?.Invoke(operation, path);
    }

    public List<string> Log { get; } = [];

    /// <summary>Makes a file or folder on the card one that the handheld does not see.</summary>
    public void Lose(DevicePath path) => _unseen.Add(path.ToString());

    public async Task<IUsbCards?> OpenAsync(CancellationToken ct)
    {
        if (OpenFails) throw new AnbernicException(ErrorKind.Unavailable, "The USB cable: it would not open.");
        if (!Plugged) return null;

        using var client = new DashboardClient(dashboard.BaseUrl);
        var capacities = new Dictionary<string, long>();
        var free = new Dictionary<string, long>();
        foreach (var card in SecondCard ? new[] { "mmc", "sdcard" } : ["mmc"])
            if (await client.BrowseAsync(DevicePath.Of(card), ct) is { } listing)
            {
                capacities[card] = listing.TotalBytes + CapacityOffset;
                free[card] = listing.FreeBytes;
            }

        Connections++;
        return new Connection(this, capacities, free);
    }

    private sealed record Found(string Path, bool IsDirectory, long Bytes, DateTimeOffset Modified);

    private sealed class Connection(
        ContainerUsb usb, Dictionary<string, long> capacities, Dictionary<string, long> free) : IUsbCards
    {
        public string Manufacturer => usb.Manufacturer;

        public string Model => usb.Model;

        public long? Capacity(string card) => capacities.TryGetValue(card, out var bytes) ? bytes : null;

        public long? FreeBytes(string card) => free.TryGetValue(card, out var bytes) ? bytes : null;

        public async Task<UsbEntry> AskAsync(DevicePath folder, UsbEntry listed, CancellationToken ct)
        {
            usb.EnsureFree();
            var path = folder.Combine(listed.Name);
            var there = Seen(await TreeAsync(folder.Root), path);
            usb.Asked.Add(path.ToString());
            IReadOnlyList<UsbEntry> now = there is null
                ? []
                : [listed with { Bytes = there.IsDirectory ? 0 : there.Bytes, Modified = there.Modified }];
            return usb.Listed(folder, now).FirstOrDefault(entry => entry.Name == listed.Name)
                ?? throw Refused($"{path} is no longer there.");
        }

        public async Task<long> DownloadAsync(
            DevicePath file, Stream destination, IProgress<long>? received, CancellationToken ct)
        {
            usb.EnsureFree();
            var tree = await TreeAsync(file.Root);
            if (Seen(tree, file) is not { IsDirectory: false } there)
                throw new AnbernicException(ErrorKind.NotFound, $"The USB cable: there is no file {file}.");

            var bytes = (await usb.Read($"{Mount(file.Root)}/{there.Path}"))!;
            var size = bytes.LongLength;
            bytes = usb.Received(bytes);
            try
            {
                usb.Before?.Invoke("download", file);
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                // Cut off: half of it has arrived.
                await destination.WriteAsync(bytes.AsMemory(0, bytes.Length / 2), CancellationToken.None);
                throw;
            }

            // In pieces, as the real one does.
            for (var at = 0; at < bytes.Length; at += 65536)
            {
                var count = Math.Min(65536, bytes.Length - at);
                await destination.WriteAsync(bytes.AsMemory(at, count), ct);
                received?.Report(at + count);
            }

            usb.Log.Add($"download {file}");
            return size;
        }

        public async Task<IReadOnlyList<UsbEntry>?> ListAsync(DevicePath folder, CancellationToken ct)
        {
            usb.EnsureFree();
            EnsureFits(folder);
            usb.Before?.Invoke("list", folder);
            var tree = await TreeAsync(folder.Root);
            var here = Find(tree, folder.Relative);
            if (folder.Relative.Length > 0 && Seen(tree, folder) is not { IsDirectory: true }) return null;

            var prefix = folder.Relative.Length == 0 ? "" : here!.Path + "/";
            return usb.Listed(folder,
            [
                .. tree
                    .Where(item => item.Path.StartsWith(prefix, StringComparison.Ordinal) &&
                                   !item.Path[prefix.Length..].Contains('/') &&
                                   !usb._unseen.Contains($"{folder.Root}/{item.Path}"))
                    .Select(item =>
                    {
                        var key = $"{folder.Root}/{item.Path}";
                        if (!usb._remembered.TryGetValue(key, out var known))
                            usb._remembered[key] = known = (item.Bytes, item.Modified);
                        return new UsbEntry(item.Path[prefix.Length..], item.IsDirectory, known.Bytes, known.Modified);
                    }),
            ]);
        }

        public async Task CreateFolderAsync(DevicePath folder, CancellationToken ct)
        {
            usb.EnsureFree();
            EnsureFits(folder);
            usb.Before?.Invoke("create", folder);
            var tree = await TreeAsync(folder.Root);
            if (Find(tree, folder.Relative) is not null) throw Refused($"{folder} is already there.");
            if (usb.Ignores?.Invoke("create", folder) == true) return;

            await usb.Run($"mkdir {Quote(Target(tree, folder))}");
            usb.Log.Add($"create {folder}");
        }

        public async Task SendAsync(
            DevicePath file, Stream content, long length, IProgress<long>? sent, CancellationToken ct)
        {
            usb.EnsureFree();
            EnsureFits(file);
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
            // Windows knows what it sent, not what arrived.
            usb._remembered[file.ToString()] =
                (length, DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            sent?.Report(length);
            usb.Log.Add($"send {file}");
        }

        public Task RenameAsync(DevicePath item, string newName, CancellationToken ct) =>
            usb.Change("rename", item, async () =>
            {
                var tree = await TreeAsync(item.Root);
                var there = Seen(tree, item) ?? throw Refused($"{item} is not there.");
                var renamed = item.Parent!.Combine(newName);
                EnsureFits(renamed);
                // The real one overwrites and leaves a ghost. Asking for that is a fault in the server.
                if (Find(tree, renamed.Relative) is { } taken && taken.Path != there.Path)
                    throw new InvalidOperationException($"Renamed onto {renamed}.");

                var folder = there.Path.Contains('/') ? there.Path[..(there.Path.LastIndexOf('/') + 1)] : "";
                await usb.Run(
                    $"mv {Quote($"{Mount(item.Root)}/{there.Path}")} {Quote($"{Mount(item.Root)}/{folder}{newName}")}");
                if (usb._remembered.Remove($"{item.Root}/{there.Path}", out var known))
                    usb._remembered[$"{item.Root}/{folder}{newName}"] = known;
                usb.Log.Add($"rename {item} {newName}");
            });

        public Task DeleteFileAsync(DevicePath file, CancellationToken ct) =>
            usb.Change("delete", file, async () =>
            {
                if (usb.Meanwhile is { } meanwhile) await meanwhile("delete", file);
                var tree = await TreeAsync(file.Root);
                if (Seen(tree, file) is not { } there) return;
                if (there.IsDirectory) throw Refused($"{file} is a folder.");

                await usb.Run($"rm {Quote($"{Mount(file.Root)}/{there.Path}")}");
                usb._remembered.Remove($"{file.Root}/{there.Path}");
                usb.Log.Add($"delete {file}");
            });

        public Task DeleteEmptyFolderAsync(DevicePath folder, CancellationToken ct) =>
            usb.Change("delete", folder, async () =>
            {
                var tree = await TreeAsync(folder.Root);
                if (Seen(tree, folder) is not { } there) return;
                if (tree.Any(item => item.Path.StartsWith(there.Path + "/", StringComparison.Ordinal) &&
                                     !usb._unseen.Contains($"{folder.Root}/{item.Path}")))
                    throw Refused($"{folder} is not empty.");

                // The real one takes what it does not list along with the folder.
                await usb.Run($"rm -r {Quote($"{Mount(folder.Root)}/{there.Path}")}");
                usb.Log.Add($"delete {folder}");
            });

        public async Task DeleteStagingAsync(DevicePath folder, CancellationToken ct)
        {
            usb.EnsureFree();
            if (folder.Relative != "MUOS/anbernic-staging")
                throw new InvalidOperationException($"Deleted {folder} with its contents.");

            var tree = await TreeAsync(folder.Root);
            if (Find(tree, folder.Relative) is not { } there) return;
            await usb.Run($"rm -r {Quote($"{Mount(folder.Root)}/{there.Path}")}");
            usb.Log.Add($"delete {folder}");
        }

        public ValueTask DisposeAsync()
        {
            usb.Connections--;
            return ValueTask.CompletedTask;
        }

        private async Task<List<Found>> TreeAsync(string card)
        {
            var output = await usb.Run($"find {Mount(card)} -mindepth 1 -printf '%y\\t%s\\t%T@\\t%P\\n'");
            return
            [
                .. output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Split('\t', 4))
                    .Select(part => new Found(part[3], part[0] == "d", long.Parse(part[1]),
                        DateTimeOffset.FromUnixTimeSeconds((long)double.Parse(part[2], CultureInfo.InvariantCulture)))),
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

    private Task<byte[]?> Read(string path) => dashboard.ReadFileAsync(path);

    private static string Quote(string value) => $"'{value.Replace("'", "'\\''")}'";
}
