using System.Security.Cryptography;
using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class FilesTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DashboardClient _client = null!;

    private DashboardReader Reader => new(_client);

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task Upload(DevicePath path, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return _client.UploadAsync(path, new MemoryStream(bytes), bytes.Length, null, Ct);
    }

    [Fact]
    public async Task Upload_then_read_back()
    {
        var path = DevicePath.Of("sdcard", "ROMS/PS/Game (Disc 1) #2.bin");
        var bytes = RandomNumberGenerator.GetBytes(300_000);

        await _client.UploadAsync(path, new MemoryStream(bytes), bytes.Length, null, Ct);

        Assert.Equal(bytes.Length, (await Reader.FindAsync(path, Ct))!.Bytes);
        var copy = new MemoryStream();
        await _client.DownloadAsync(path, copy, Ct);
        Assert.Equal(bytes, copy.ToArray());
        Assert.Equal(bytes[^1000..], await _client.ReadTailAsync(path, 1000, Ct));
        Assert.Equal(bytes[..1000], await _client.ReadStartAsync(path, 1000, Ct));
    }

    /// <summary>Takes each report as it comes; System.Progress may deliver them later.</summary>
    private sealed class Reports(List<long> received) : IProgress<long>
    {
        public void Report(long value) => received.Add(value);
    }

    [Fact]
    public async Task A_kept_copy_goes_where_it_is_told_and_says_how_far_it_is()
    {
        var file = DevicePath.Of("mmc", "ROMS/PS/a.bin");
        var bytes = RandomNumberGenerator.GetBytes(300_000);
        await _client.UploadAsync(file, new MemoryStream(bytes), bytes.Length, null, Ct);
        var folder = Directory.CreateTempSubdirectory("anbernic-keep").FullName;
        try
        {
            var target = Path.Combine(folder, "deep", "a (2).bin");
            var received = new List<long>();

            await new BackupStore(folder, TimeProvider.System)
                .KeepAsAsync(Reader, file, target, Ct, new Reports(received));

            Assert.Equal(bytes, await File.ReadAllBytesAsync(target, Ct));
            Assert.Equal(bytes.Length, received[^1]);
            Assert.Equal(received.Order(), received);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task An_empty_file_reads_as_empty()
    {
        var path = DevicePath.Of("mmc", "MUOS/empty.cfg");
        await Upload(path, "");

        Assert.Empty(await _client.ReadTailAsync(path, 100, Ct));
        Assert.Empty(await _client.ReadStartAsync(path, 100, Ct));
    }

    [Fact]
    public async Task Listing_has_sizes_folders_and_free_space()
    {
        await Upload(DevicePath.Of("mmc", "ROMS/PS/a.bin"), "abc");

        var listing = await _client.BrowseAsync(DevicePath.Of("mmc", "ROMS"), Ct);

        var folder = Assert.Single(listing!.Items);
        Assert.True(folder.IsDirectory);
        Assert.Equal("PS", folder.Name);
        Assert.True(listing.FreeBytes > 0);
        Assert.False(listing.Protected);
    }

    [Fact]
    public async Task Find_ignores_case_on_a_card()
    {
        await Upload(DevicePath.Of("mmc", "MUOS/bios/scph101.bin"), "bios");

        var found = await Reader.FindAsync(DevicePath.Of("mmc", "MUOS/bios/SCPH101.BIN"), Ct);

        Assert.Equal("scph101.bin", found!.Name);
    }

    [Fact]
    public async Task Browse_of_a_missing_folder_is_null()
    {
        Assert.Null(await _client.BrowseAsync(DevicePath.Of("mmc", "ROMS/Nothing"), Ct));
        Assert.Null(await Reader.FindAsync(DevicePath.Of("mmc", "ROMS/Nothing/a.bin"), Ct));
    }

    [Fact]
    public async Task Upload_without_unlock_is_NeedsUnlock()
    {
        using var locked = new DashboardClient(dashboard.BaseUrl);
        var path = DevicePath.Of("mmc", "ROMS/a.bin");

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => locked.UploadAsync(path, new MemoryStream([1]), 1, null, Ct));

        Assert.Equal(ErrorKind.NeedsUnlock, error.Kind);
        Assert.Null(await Reader.FindAsync(path, Ct));
    }

    [Fact]
    public async Task Move_replaces_the_target()
    {
        var from = DevicePath.Of("mmc", "MUOS/anbernic-staging/x/0-a.txt");
        var to = DevicePath.Of("mmc", "ROMS/PS/a.txt");
        await Upload(to, "old");
        await Upload(from, "new");

        await _client.MoveAsync(from, to, Ct);

        Assert.Equal("new", Encoding.UTF8.GetString(await _client.ReadStartAsync(to, 100, Ct)));
        Assert.Null(await Reader.FindAsync(from, Ct));
    }

    [Fact]
    public async Task RemoveStaging_removes_only_staging_folders()
    {
        await Upload(DevicePath.Of("mmc", "MUOS/anbernic-staging/x/0-a.txt"), "a");
        await Upload(DevicePath.Of("mmc", "ROMS/PS/a.txt"), "a");

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => _client.RemoveStagingAsync(DevicePath.Of("mmc", "ROMS"), Ct));
        await _client.RemoveStagingAsync(DevicePath.Of("mmc", "MUOS/anbernic-staging"), Ct);
        await _client.RemoveStagingAsync(DevicePath.Of("mmc", "MUOS/anbernic-staging"), Ct);

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.NotNull(await Reader.FindAsync(DevicePath.Of("mmc", "ROMS/PS/a.txt"), Ct));
        Assert.Null(await _client.BrowseAsync(DevicePath.Of("mmc", "MUOS/anbernic-staging"), Ct));
    }

    [Fact]
    public async Task A_file_in_a_hidden_folder_is_read_and_removed_on_its_own()
    {
        const string Hidden = "/mnt/mmc/ROMS/PS/Game/.hidden/";
        await dashboard.WriteFileAsync(Hidden + "Disc (1) #1.chd", "one"u8.ToArray());
        await dashboard.WriteFileAsync(Hidden + "other.chd", "two"u8.ToArray());
        var disc = DevicePath.Of("mmc", "ROMS/PS/Game/.hidden/Disc (1) #1.chd");

        var copy = new MemoryStream();
        await _client.DownloadAsync(disc, copy, Ct);
        await _client.RemoveFileAsync(disc, Ct);
        await _client.RemoveFileAsync(disc, Ct); // already gone counts as done

        Assert.Equal("one"u8.ToArray(), copy.ToArray());
        Assert.Null(await dashboard.ReadFileAsync(Hidden + "Disc (1) #1.chd"));
        Assert.NotNull(await dashboard.ReadFileAsync(Hidden + "other.chd"));
    }

    [Theory]
    [InlineData("system", "share/info/config/a.cfg")]
    [InlineData("boot", "x")]
    [InlineData("mmc", "")]
    public async Task Nothing_is_removed_off_a_card(string root, string relative)
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => _client.RemoveFileAsync(DevicePath.Of(root, relative), Ct));

        Assert.Equal(ErrorKind.Refused, error.Kind);
    }

    [Fact]
    public async Task Only_an_empty_folder_is_removed()
    {
        var file = DevicePath.Of("mmc", "ROMS/PS/Game/a.bin");
        var folder = file.Parent!;
        await Upload(file, "a");

        Assert.False(await _client.RemoveEmptyFolderAsync(folder, Ct));
        Assert.NotNull(await Reader.FindAsync(file, Ct));

        await _client.RemoveFileAsync(file, Ct);

        Assert.True(await _client.RemoveEmptyFolderAsync(folder, Ct));
        Assert.Null(await _client.BrowseAsync(folder, Ct));
        Assert.True(await _client.RemoveEmptyFolderAsync(folder, Ct));
    }

    [Theory]
    [InlineData("ROMS")]
    [InlineData("MUOS/save")]
    public async Task A_main_folder_is_never_removed(string relative)
    {
        await dashboard.ExecAsync($"mkdir -p /mnt/mmc/{relative}");
        var folder = DevicePath.Of("mmc", relative);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => _client.RemoveEmptyFolderAsync(folder, Ct));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.NotNull(await _client.BrowseAsync(folder, Ct));
    }

    [Fact]
    public async Task A_card_that_is_gone_does_not_count_as_removed()
    {
        // Nothing is plugged into usb, and the dashboard answers "not found" for what is on it.
        var file = DevicePath.Of("usb", "ROMS/PS/a.bin");

        await Assert.ThrowsAsync<AnbernicException>(() => _client.RemoveFileAsync(file, Ct));
        await Assert.ThrowsAsync<AnbernicException>(() => _client.RemoveEmptyFolderAsync(file.Parent!, Ct));
    }

    [Fact]
    public async Task Removing_without_unlock_is_NeedsUnlock()
    {
        var file = DevicePath.Of("mmc", "ROMS/PS/a.bin");
        await Upload(file, "a");
        using var locked = new DashboardClient(dashboard.BaseUrl);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => locked.RemoveFileAsync(file, Ct));

        Assert.Equal(ErrorKind.NeedsUnlock, error.Kind);
        Assert.NotNull(await Reader.FindAsync(file, Ct));
    }

    [Fact]
    public async Task System_config_can_be_written_and_boot_cannot()
    {
        var config = DevicePath.Of("system", "share/info/config/a.cfg");

        await Upload(config, "x = 1");
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Upload(DevicePath.Of("boot", "x"), "x"));

        Assert.NotNull(await dashboard.ReadFileAsync("/opt/muos/share/info/config/a.cfg"));
        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Null(await dashboard.ReadFileAsync("/mnt/boot/x"));
    }
}
