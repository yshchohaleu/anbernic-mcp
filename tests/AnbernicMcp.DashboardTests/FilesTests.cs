using System.Security.Cryptography;
using System.Text;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class FilesTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DashboardClient _client = null!;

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

        Assert.Equal(bytes.Length, (await _client.FindAsync(path, Ct))!.Bytes);
        var copy = new MemoryStream();
        await _client.DownloadAsync(path, copy, Ct);
        Assert.Equal(bytes, copy.ToArray());
        Assert.Equal(bytes[^1000..], await _client.ReadTailAsync(path, 1000, Ct));
        Assert.Equal(bytes[..1000], await _client.ReadStartAsync(path, 1000, Ct));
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

        var found = await _client.FindAsync(DevicePath.Of("mmc", "MUOS/bios/SCPH101.BIN"), Ct);

        Assert.Equal("scph101.bin", found!.Name);
    }

    [Fact]
    public async Task Browse_of_a_missing_folder_is_null()
    {
        Assert.Null(await _client.BrowseAsync(DevicePath.Of("mmc", "ROMS/Nothing"), Ct));
        Assert.Null(await _client.FindAsync(DevicePath.Of("mmc", "ROMS/Nothing/a.bin"), Ct));
    }

    [Fact]
    public async Task Upload_without_unlock_is_NeedsUnlock()
    {
        using var locked = new DashboardClient(dashboard.BaseUrl);
        var path = DevicePath.Of("mmc", "ROMS/a.bin");

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => locked.UploadAsync(path, new MemoryStream([1]), 1, null, Ct));

        Assert.Equal(ErrorKind.NeedsUnlock, error.Kind);
        Assert.Null(await _client.FindAsync(path, Ct));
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
        Assert.Null(await _client.FindAsync(from, Ct));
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
        Assert.NotNull(await _client.FindAsync(DevicePath.Of("mmc", "ROMS/PS/a.txt"), Ct));
        Assert.Null(await _client.BrowseAsync(DevicePath.Of("mmc", "MUOS/anbernic-staging"), Ct));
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
