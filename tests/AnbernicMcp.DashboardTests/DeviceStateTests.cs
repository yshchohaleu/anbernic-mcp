using System.Text;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class DeviceStateTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DashboardClient _client = null!;
    private DeviceState _state = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
        _state = new DeviceState(_client, TimeProvider.System);
    }

    public async ValueTask DisposeAsync() => await dashboard.ResetCardsAsync();

    [Fact]
    public async Task In_menus_passes()
    {
        var status = await _state.EnsureInMenusAsync(Ct);

        Assert.Equal("muxfrontend", status.Process);
        Assert.Null(status.Content);
        Assert.Equal("2606.0", status.Version);
        Assert.Equal(80, status.BatteryPercent);
        Assert.False(status.Charging);
    }

    [Fact]
    public async Task Running_game_is_refused()
    {
        await dashboard.SetRunningAsync("retroarch", "Crash");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => _state.EnsureInMenusAsync(Ct));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("Crash", error.Message);
    }

    [Fact]
    public async Task Stale_status_is_refused()
    {
        await dashboard.ExecAsync("touch /run/fake/frozen");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => _state.EnsureInMenusAsync(Ct));

        Assert.Equal(ErrorKind.Unavailable, error.Kind);
    }

    [Fact]
    public async Task Detail_is_read()
    {
        var detail = await _state.ReadDetailAsync(Ct);

        Assert.Equal(41, detail.GetProperty("runtime").GetProperty("temperature").GetInt32());
    }

    [Fact]
    public async Task Location_prefers_sd2_when_it_has_the_folder()
    {
        var layout = new CardLayout();
        var reader = new DashboardReader(_client);

        Assert.Equal(["mmc", "sdcard"], await layout.GetCardsAsync(reader, Ct));
        Assert.Equal("mmc/MUOS/save", (await layout.LocateAsync(reader, "save", Ct)).ToString());

        var bytes = Encoding.UTF8.GetBytes("x");
        await _client.UploadAsync(DevicePath.Of("sdcard", "MUOS/save/file/a.srm"),
            new MemoryStream(bytes), bytes.Length, null, Ct);

        Assert.Equal("sdcard/MUOS/save", (await layout.LocateAsync(reader, "save", Ct)).ToString());
    }
}
