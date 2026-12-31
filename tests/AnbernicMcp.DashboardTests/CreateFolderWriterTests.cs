using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class CreateFolderWriterTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DevicePath Nested = DevicePath.Of("mmc", "ROMS/Arcade/Home Brew é");

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-folder").FullName;
    private readonly ContainerUsb _usb = new(dashboard);
    // Never unlocked: the cable needs no code, and the dashboard is only read.
    private readonly DashboardClient _locked = new(dashboard.BaseUrl);
    private DeviceWriter _wifi = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _wifi = new DeviceWriter(await dashboard.UnlockedClientAsync(), new BackupStore(_pc, TimeProvider.System));
    }

    public async ValueTask DisposeAsync()
    {
        _locked.Dispose();
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private async Task<UsbWriter> Cable() =>
        new((await _usb.OpenAsync(Ct))!, Parts.Wifi(_locked), _locked, new BackupStore(_pc, TimeProvider.System));

    private async Task<bool> IsFolder(string path) =>
        (await dashboard.ExecAsync($"[ -d '{path}' ] && echo yes || echo no")).Trim() == "yes";

    [Fact]
    public async Task Over_wifi_makes_the_folder_and_those_above_it()
    {
        await _wifi.CreateFolderAsync(Nested, Ct);

        Assert.True(await IsFolder("/mnt/mmc/ROMS/Arcade/Home Brew é"));
    }

    [Fact]
    public async Task Over_wifi_makes_one_in_the_config_folder()
    {
        await _wifi.CreateFolderAsync(DevicePath.Of("system", "share/info/config/My Core"), Ct);

        Assert.True(await IsFolder("/opt/muos/share/info/config/My Core"));
    }

    [Fact]
    public async Task Over_wifi_a_folder_already_there_is_not_reported_made()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => _wifi.CreateFolderAsync(DevicePath.Of("mmc", "ROMS"), Ct));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Equal("mmc/ROMS is already on the handheld.", error.Message);
    }

    [Fact]
    public async Task Over_the_cable_makes_the_folder_and_those_above_it()
    {
        await using var writer = await Cable();

        await writer.CreateFolderAsync(Nested, Ct);

        Assert.True(await IsFolder("/mnt/mmc/ROMS/Arcade/Home Brew é"));
        Assert.Equal(["create mmc/ROMS/Arcade", "create mmc/ROMS/Arcade/Home Brew é"], _usb.Log);
    }

    [Fact]
    public async Task A_folder_the_handheld_does_not_make_is_not_reported_made()
    {
        _usb.Ignores = (operation, _) => operation == "create";
        await using var writer = await Cable();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => writer.CreateFolderAsync(DevicePath.Of("mmc", "ROMS/New"), Ct));

        Assert.StartsWith(
            "Nothing on the handheld was changed. The handheld did not create mmc/ROMS/New.", error.Message);
    }

    [Fact]
    public async Task A_failure_part_way_removes_what_was_made()
    {
        _usb.Before = (operation, path) =>
        {
            if (operation == "create" && path.Name == "Two")
                throw new AnbernicException(ErrorKind.Unavailable, "The handheld said no.");
        };
        await using var writer = await Cable();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => writer.CreateFolderAsync(DevicePath.Of("mmc", "ROMS/One/Two"), Ct));

        Assert.StartsWith("Nothing on the handheld was changed. The handheld said no.", error.Message);
        Assert.False(await IsFolder("/mnt/mmc/ROMS/One"));
    }

    [Fact]
    public async Task A_create_with_no_answer_does_not_claim_nothing_changed()
    {
        _usb.Before = (operation, _) =>
        {
            if (operation == "create")
                throw new AnbernicException(ErrorKind.Unavailable, "The handheld did not answer.")
                {
                    CableUnanswered = true,
                };
        };
        await using var writer = await Cable();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => writer.CreateFolderAsync(DevicePath.Of("mmc", "ROMS/New"), Ct));

        Assert.Equal(
            "The handheld did not answer. It is not known whether mmc/ROMS/New was created.", error.Message);
    }

    [Theory]
    [InlineData("usb", "games")]
    [InlineData("system", "share/info/config/a")]
    public async Task The_cable_refuses_what_it_does_not_reach(string root, string path)
    {
        await using var writer = await Cable();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => writer.CreateFolderAsync(DevicePath.Of(root, path), Ct));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Empty(_usb.Log);
    }
}
