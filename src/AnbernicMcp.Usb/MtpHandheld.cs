using AnbernicMcp.Device;
using MediaDevices;

namespace AnbernicMcp.Usb;

/// <summary>The handheld on a USB cable, as Windows shows it when its USB function is MTP.</summary>
public sealed class MtpHandheld : IUsbHandheld
{
    private const string DeviceId = "VID_1D6B&PID_0100";
    private const string Maker = "MustardOS";

    // How long a call may take, and how long a copy may stand still. Finding the handheld takes seconds.
    private static readonly TimeSpan Allowance = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Opening = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Closing = TimeSpan.FromSeconds(10);

    // Planning and applying hold the cable twice at once, and closing one hold must not cut the other.
    private readonly SharedConnection<MediaDevice> _connection;

    private readonly UsbCalls _calls = new();

    public MtpHandheld() => _connection = new SharedConnection<MediaDevice>(CloseAsync);

    public async Task<IUsbCards?> OpenAsync(CancellationToken ct)
    {
        Task<MediaDevice?> Open() => _calls.RunAsync("opening the connection", Find, Opening, ct);
        return await _connection.TakeAsync(Open, ct) is { } held ? new Cards(held, _calls) : null;
    }

    private static MediaDevice? Find()
    {
        foreach (var device in MediaDeviceManager.Instance.GetDevices() ?? [])
        {
            if (device.DeviceId.Contains(DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                device.Connect();
                if (Maker.Equals(device.Manufacturer, StringComparison.OrdinalIgnoreCase)) return device;

                device.Disconnect();
            }

            device.Dispose();
        }

        return null;
    }

    private async Task CloseAsync(MediaDevice device)
    {
        void Close()
        {
            device.Disconnect();
            device.Dispose();
        }

        // Behind a call that has had no answer this one would wait too, so it is left to happen when it can.
        if (_calls.Busy)
        {
            _ = Task.Run(Close).ContinueWith(done => _ = done.Exception, TaskScheduler.Default);
            return;
        }

        try
        {
            await _calls.RunAsync("closing the connection", () =>
            {
                Close();
                return true;
            }, Closing, CancellationToken.None);
        }
        catch (AnbernicException)
        {
            // Unplugged already: there is nothing more to do.
        }
    }

    /// <summary>One hold on the connection. The library's calls block, so each runs on the thread pool.</summary>
    /// <remarks>
    /// Each call to the library either only looks or does one thing to the card: one that gets no answer may still
    /// run later, and must not then go on to change something.
    /// </remarks>
    private sealed class Cards(SharedConnection<MediaDevice>.Held held, UsbCalls calls) : IUsbCards
    {
        private readonly MediaDevice _device = held.Value;

        public string Manufacturer => _device.Manufacturer ?? "";

        public string Model => _device.Model ?? "";

        public long? Capacity(string card) => Now($"asking for the size of {card}", () => Drive(card)?.TotalSize);

        public long? FreeBytes(string card) =>
            Now($"asking for the free space on {card}", () => Drive(card)?.AvailableFreeSpace);

        public Task<IReadOnlyList<UsbEntry>?> ListAsync(DevicePath folder, CancellationToken ct) =>
            SteadyListing.ReadAsync(folder.ToString(), () => calls.RunAsync<IReadOnlyList<UsbEntry>?>(
                $"listing {folder}", () =>
                {
                    var path = On(folder);
                    return _device.DirectoryExists(path)
                        ? [.. _device.GetDirectoryInfo(path).EnumerateFileSystemInfos().Select(Entry)]
                        : null;
                }, Allowance, ct));

        public Task DownloadAsync(
            DevicePath file, Stream destination, IProgress<long>? received, CancellationToken ct) =>
            calls.CopyAsync(
                $"receiving {file}", destination, to => _device.DownloadFile(On(file), to), received, Allowance, ct);

        public async Task CreateFolderAsync(DevicePath folder, CancellationToken ct)
        {
            await Run($"looking whether {folder} is there", () => EnsureFree(folder), ct);
            await Run($"creating the folder {folder}", () => _device.CreateDirectory(On(folder)), ct);
        }

        public async Task SendAsync(
            DevicePath file, Stream content, long length, IProgress<long>? sent, CancellationToken ct)
        {
            await Run($"looking whether {file} is there", () => EnsureFree(file), ct);
            await calls.CopyAsync(
                $"sending {file}", content, from => _device.UploadFile(from, On(file)), sent, Allowance, ct);
        }

        public async Task RenameAsync(DevicePath item, string newName, CancellationToken ct)
        {
            // A name that differs only in letter case is the item's own.
            if (!newName.Equals(item.Name, StringComparison.OrdinalIgnoreCase))
            {
                var target = item.Parent!.Combine(newName);
                await Run($"looking whether {target} is there", () => EnsureFree(target), ct);
            }

            await Run($"renaming {item} to {newName}", () => _device.Rename(On(item), newName), ct);
        }

        public async Task DeleteFileAsync(DevicePath file, CancellationToken ct)
        {
            var there = await calls.RunAsync($"looking for {file}", () =>
            {
                var path = On(file);
                if (_device.FileExists(path)) return true;
                if (_device.DirectoryExists(path)) throw Refused($"{file} is a folder.");
                // Not there is fine. A card that is not there says nothing about the file.
                if (!_device.DirectoryExists(On(DevicePath.Of(file.Root))))
                    throw Refused($"the card {file.Root} is not there.");
                return false;
            }, Allowance, ct);

            if (there) await Run($"deleting {file}", () => _device.DeleteFile(On(file)), ct);
        }

        public async Task DeleteEmptyFolderAsync(DevicePath folder, CancellationToken ct)
        {
            if (await ListAsync(folder, ct) is not { } listed) return;
            if (listed.Count > 0) throw Refused($"{folder} is not empty.");

            await Run($"deleting the folder {folder}", () => _device.DeleteDirectory(On(folder), false), ct);
        }

        public async Task DeleteStagingAsync(DevicePath folder, CancellationToken ct)
        {
            // The one folder that goes with what is in it: the server's own.
            if (folder.Relative != "MUOS/anbernic-staging") throw Refused($"{folder} is not the server's own.");

            if (await calls.RunAsync(
                    $"looking for {folder}", () => _device.DirectoryExists(On(folder)), Allowance, ct))
                await Run($"deleting the folder {folder}", () => _device.DeleteDirectory(On(folder), true), ct);
        }

        public ValueTask DisposeAsync() => held.DisposeAsync();

        private Task Run(string what, Action call, CancellationToken ct) => calls.RunAsync(what, () =>
        {
            call();
            return true;
        }, Allowance, ct);

        private T Now<T>(string what, Func<T> call) =>
            calls.RunAsync(what, call, Allowance, CancellationToken.None).GetAwaiter().GetResult();

        // A card with nothing in it may still be offered, with no size.
        private MediaDriveInfo? Drive(string card)
        {
            var name = On(DevicePath.Of(card));
            return _device.GetDrives()?.FirstOrDefault(drive =>
                name.Equals(drive.Name?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) && drive.TotalSize > 0);
        }

        // Never send over, or rename onto, a name that exists: the handheld would keep two under it.
        private void EnsureFree(DevicePath item)
        {
            var path = On(item);
            if (_device.FileExists(path) || _device.DirectoryExists(path)) throw Refused($"{item} is already there.");
        }

        private static string On(DevicePath path)
        {
            var card = path.Root switch
            {
                "mmc" => @"\SD1",
                "sdcard" => @"\SD2",
                _ => throw Refused($"it does not reach {path.Root}."),
            };
            return path.Relative.Length == 0 ? card : $@"{card}\{path.Relative.Replace('/', '\\')}";
        }

        private static UsbEntry Entry(MediaFileSystemInfo item)
        {
            var folder = item.Attributes.HasFlag(MediaFileAttributes.Directory);
            return new UsbEntry(item.Name, folder, folder ? 0 : (long)item.Length, Utc(item.LastWriteTime));
        }

        // USB gives the time on the handheld's clock and no zone. The handheld and the PC are taken to share one.
        private static DateTimeOffset Utc(DateTime? time) => time is { Year: > 1970 } known
            ? new DateTimeOffset(DateTime.SpecifyKind(known, DateTimeKind.Local)).ToUniversalTime()
            : DateTimeOffset.UnixEpoch;

        private static AnbernicException Refused(string why) => new(ErrorKind.Unavailable, $"The USB cable: {why}");
    }
}
