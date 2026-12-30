using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

/// <summary>The cards read over the cable, compared with what the dashboard shows of them.</summary>
[Collection("dashboard")]
public class UsbReadTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-usbread").FullName;
    private readonly ContainerUsb _usb = new(dashboard);
    // Gets no answer: whatever is read with this one behind the reader is read over the cable.
    private readonly DashboardClient _silent = new(dashboard.BaseUrl, new DroppingHandler(_ => true));
    private DashboardClient _live = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _live = await dashboard.UnlockedClientAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _silent.Dispose();
        Directory.Delete(_pc, recursive: true);
        await dashboard.ResetCardsAsync();
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private UsbReader Cable(DashboardClient? others = null) =>
        new(_usb.OpenAsync, new DashboardReader(others ?? _silent));

    private sealed class Readers(Func<ICardReader> open) : ICardReaders
    {
        public Task<ICardReader> OpenAsync(CancellationToken ct) => Task.FromResult(open());

        public Task<ICardReader> OpenAsync(bool overUsb, CancellationToken ct) => OpenAsync(ct);
    }

    // What matters in a listing. A folder's size means nothing, and dates are compared to the second.
    private static List<(string, bool, bool, long, long)> Shown(Listing listing) =>
    [
        .. listing.Items.OrderBy(item => item.Name, StringComparer.Ordinal).Select(item =>
            (item.Name, item.IsDirectory, item.IsLink, item.IsDirectory ? 0 : item.Bytes,
                item.Modified.ToUnixTimeSeconds())),
    ];

    [Fact]
    public async Task Lists_and_finds_like_the_dashboard()
    {
        // SD2, whose free space in the container changes only when the test writes to it.
        await Card("/mnt/sdcard/ROMS/PS/Game.chd", "twelve bytes");
        await Card("/mnt/sdcard/ROMS/PS/Pokémon – ポケ.srm", "save");
        await Card("/mnt/sdcard/ROMS/PS/discs/one.bin", "1");
        var folder = DevicePath.Of("sdcard", "ROMS/PS");
        await using var cable = Cable();
        var wifi = new DashboardReader(_live);

        var shown = (await cable.BrowseAsync(folder, Ct))!;
        var expected = (await wifi.BrowseAsync(folder, Ct))!;

        Assert.True(cable.OverUsb);
        Assert.Equal(Shown(expected), Shown(shown));
        Assert.Equal((expected.TotalBytes, expected.FreeBytes, false), (shown.TotalBytes, shown.FreeBytes, shown.Protected));
        Assert.Equal(await wifi.CardsAsync(Ct), await cable.CardsAsync(Ct));
        Assert.Equal("Game.chd", (await cable.FindAsync(folder.Combine("GAME.CHD"), Ct))!.Name);
        Assert.Equal(4, (await cable.FindAsync(folder.Combine("Pokémon – ポケ.srm"), Ct))!.Bytes);
        Assert.Null(await cable.BrowseAsync(folder.Combine("nothing"), Ct));
        Assert.Null(await cable.BrowseAsync(folder.Combine("Game.chd"), Ct));
    }

    // muOS replaces its play records by rename. Windows is not told, and goes on saying what it saw first.
    [Theory]
    [InlineData("{\"launches\": 2, \"last_played\": 1798654552}\n")]
    [InlineData("{}\n")]
    public async Task A_file_the_handheld_replaced_reads_whole(string now)
    {
        var record = DevicePath.Of("mmc", "MUOS/info/track/port.json");
        await Card("/mnt/mmc/MUOS/info/track/port.json", "{\"launches\": 1}\n");
        await dashboard.ExecAsync("touch -d 2020-01-01 /mnt/mmc/MUOS/info/track/port.json");
        await using (var first = Cable()) await first.BrowseAsync(record.Parent!, Ct);
        await Card("/mnt/mmc/MUOS/info/track/port.json", now);
        await using var cable = Cable();

        var read = await new FileReader(new Readers(() => Cable())).ReadAsync(record, null, Ct);
        var listed = (await cable.BrowseAsync(record.Parent!, Ct))!;
        var found = (await cable.FindAsync(record, Ct))!;
        var expected = (await new DashboardReader(_live).BrowseAsync(record.Parent!, Ct))!;

        Assert.Equal((now, (long)now.Length), (read.Text, read.TotalBytes));
        Assert.Equal(Shown(expected), Shown(listed));
        Assert.Equal(((long)now.Length, expected.Find(record)!.Modified), (found.Bytes, found.Modified));
    }

    [Fact]
    public async Task Only_the_one_looked_for_is_asked_about()
    {
        await Card("/mnt/mmc/ROMS/PS/a.chd", "a");
        await Card("/mnt/mmc/ROMS/PS/b.chd", "b");
        await using var cable = Cable();

        await cable.FindAsync(DevicePath.Of("mmc", "ROMS/PS/b.chd"), Ct);

        Assert.Equal(["mmc/ROMS/PS/b.chd"], _usb.Asked);
    }

    [Fact]
    public async Task Counting_what_a_folder_holds_asks_about_none_of_it()
    {
        await Card("/mnt/mmc/ROMS/PS/a.chd", "a");
        await Card("/mnt/mmc/ROMS/PS/b.chd", "b");
        await using var cable = Cable();

        Assert.Equal(2, await cable.CountAsync(DevicePath.Of("mmc", "ROMS/PS"), Ct));
        Assert.Null(await cable.CountAsync(DevicePath.Of("mmc", "ROMS/nothing"), Ct));
        Assert.Empty(_usb.Asked);
    }

    // Asking about each of a thousand games would take long. What the dashboard shows the same is taken as it is.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_crowded_folder_is_read_as_it_is_now(bool answers)
    {
        var folder = DevicePath.Of("mmc", "ROMS/PS");
        await dashboard.ExecAsync("mkdir -p /mnt/mmc/ROMS/PS && cd /mnt/mmc/ROMS/PS && " +
            "for i in $(seq 101); do echo $i > $i.srm; done && touch -d 2020-01-01 *.srm");
        await using (var first = Cable()) await first.BrowseAsync(folder, Ct);
        await Card("/mnt/mmc/ROMS/PS/7.srm", "a longer save");
        var client = answers ? _live : _silent;
        await using var cable = new UsbReader(_usb.OpenAsync, new DashboardReader(client), Parts.Wifi(client));
        _usb.Asked.Clear();

        var listed = (await cable.BrowseAsync(folder, Ct))!;

        Assert.Equal(Shown((await new DashboardReader(_live).BrowseAsync(folder, Ct))!), Shown(listed));
        if (answers) Assert.Equal(["mmc/ROMS/PS/7.srm"], _usb.Asked);
        else Assert.Equal(listed.Items.Count, _usb.Asked.Count);
    }

    [Fact]
    public async Task A_card_that_is_not_in_is_not_listed()
    {
        _usb.SecondCard = false;
        await using var cable = Cable();

        Assert.Equal(["mmc"], await cable.CardsAsync(Ct));
        Assert.Null(await cable.BrowseAsync(DevicePath.Of("sdcard"), Ct));
    }

    [Fact]
    public async Task One_connection_serves_a_reader_and_is_closed_with_it()
    {
        await using (var cable = Cable())
        {
            Assert.Equal(0, _usb.Connections);
            await cable.CardsAsync(Ct);
            await cable.BrowseAsync(DevicePath.Of("mmc"), Ct);
            Assert.Equal(1, _usb.Connections);
        }

        Assert.Equal(0, _usb.Connections);
    }

    [Fact]
    public async Task A_secret_is_masked()
    {
        await Card("/mnt/mmc/MUOS/pickles/settings/net.ini", "ssid = home\npassword = hunter2\n");

        var read = await new FileReader(new Readers(() => Cable()))
            .ReadAsync(DevicePath.Of("mmc", "MUOS/pickles/settings/net.ini"), null, Ct);

        Assert.Equal("ssid = home\npassword = ********\n", read.Text);
    }

    [Fact]
    public async Task The_end_of_a_log_is_read()
    {
        var log = await LongLog();

        var end = await new FileReader(new Readers(() => Cable())).ReadAsync(log, 2, Ct);

        Assert.Equal("line 39999\nline 40000\n", end.Text);
        Assert.True(end.Truncated);
    }

    [Fact]
    public async Task Only_the_start_of_a_long_file_is_shown()
    {
        var log = await LongLog();

        var start = await new FileReader(new Readers(() => Cable())).ReadAsync(log, null, Ct);

        Assert.StartsWith("line 1\nline 2\n", start.Text);
        Assert.Equal(FileReader.MaxBytes, start.Text.Length);
        Assert.True(start.Truncated);
    }

    // About 400 KB, four times what is shown of a file.
    private async Task<DevicePath> LongLog()
    {
        await Card("/mnt/mmc/MUOS/log/long.log",
            string.Concat(Enumerable.Range(1, 40_000).Select(number => $"line {number}\n")));
        return DevicePath.Of("mmc", "MUOS/log/long.log");
    }

    [Fact]
    public async Task Other_storages_stay_on_the_dashboard()
    {
        // The cable is not even opened for them.
        _usb.OpenFails = true;
        await using var cable = Cable(_live);
        var cores = DevicePath.Of("system", "share/info/manifest/core.json");

        Assert.NotNull(await cable.BrowseAsync(DevicePath.Of("system"), Ct));
        var content = new MemoryStream();
        await cable.DownloadAsync(cores, content, Ct);

        Assert.Contains("Sony PlayStation", Encoding.UTF8.GetString(content.ToArray()));
        Assert.StartsWith("{", Encoding.UTF8.GetString(await cable.ReadStartAsync(cores, 10, Ct)));
        Assert.EndsWith("}", Encoding.UTF8.GetString(await cable.ReadTailAsync(cores, 10, Ct)).TrimEnd());
    }

    [Fact]
    public async Task Pulled_before_use_says_to_plan_again()
    {
        _usb.Plugged = false;
        await using var cable = Cable();

        var error = await Assert.ThrowsAsync<AnbernicException>(() => cable.BrowseAsync(DevicePath.Of("mmc"), Ct));

        Assert.Equal(ErrorKind.Unavailable, error.Kind);
        Assert.Equal("The handheld is no longer on the USB cable. Plan it again.", error.Message);
    }

    [Fact]
    public async Task A_download_cut_off_keeps_no_copy()
    {
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save a");
        _usb.Before = (operation, _) =>
        {
            if (operation == "download") throw new AnbernicException(ErrorKind.Unavailable, "The USB cable: pulled.");
        };
        var file = DevicePath.Of("mmc", "MUOS/save/file/a.srm");
        await using var cable = Cable();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => new BackupStore(_pc, TimeProvider.System).KeepAsync(cable, file, _pc, Ct));

        Assert.Equal("The USB cable: pulled.", error.Message);
        Assert.False(File.Exists(BackupStore.PathIn(_pc, file)));
    }

    // Nobody knows that the real cable fails loudly, and a copy is what is left once a file is removed or replaced.
    [Fact]
    public async Task A_download_that_ends_early_is_not_taken_as_whole()
    {
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save a");
        _usb.Received = bytes => bytes[..3];
        var file = DevicePath.Of("mmc", "MUOS/save/file/a.srm");
        await using var cable = Cable();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => new BackupStore(_pc, TimeProvider.System).KeepAsync(cable, file, _pc, Ct));

        Assert.Equal("Only 3 of the 6 bytes of mmc/MUOS/save/file/a.srm arrived over USB. Try again.", error.Message);
        Assert.False(File.Exists(BackupStore.PathIn(_pc, file)));
    }
}
