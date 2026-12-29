using System.Security.Cryptography;
using System.Text;
using AnbernicMcp.Device;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class GameCheckTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The port list must come from the card when the card has one.</summary>
    private sealed class NoInternet : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("The server went to the internet.");
    }

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-check").FullName;
    private GameCheck _check = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        var client = await dashboard.UnlockedClientAsync();
        var layout = new CardLayout();
        _check = new GameCheck(new DashboardReaders(client), new DeviceState(client, TimeProvider.System),
            Parts.Wifi(client), layout, Parts.Catalogues(client, layout, _pc), new BiosInspector(layout),
            new PortCatalogue(new NoInternet()));
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private Task Write(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private static string Md5(string text) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task SetUpCard()
    {
        // The handheld prefers its own copy of core.json over the one shipped with the system.
        await Write("/mnt/mmc/MUOS/info/manifest/core.json", $$"""
            { "Sony PlayStation": { "friendly": ["ps1"], "default": "pcsx rearmed", "bios": [
              { "file": "SCPH101.BIN", "hash": "{{Md5("good")}}" },
              { "file": "scph7001.bin", "hash": "{{Md5("expected")}}" },
              { "file": "nohash.bin", "hash": "" },
              { "file": "sub/missing.bin", "hash": "{{Md5("x")}}" } ] } }
            """);
        await Write("/mnt/mmc/MUOS/bios/scph101.bin", "good");
        await Write("/mnt/mmc/MUOS/bios/scph7001.bin", "something else");
        await Write("/mnt/mmc/MUOS/bios/nohash.bin", "anything");
        await Write("/mnt/mmc/MUOS/PortMaster/config/020_portmaster.source.json", """
            { "data": { "info": {
              "crash.zip": { "attr": { "title": "Crash Test: Racing" }, "items": ["Crash Test.sh", "crashtest"] },
              "2048.zip": { "attr": { "title": "2048" }, "items": ["2048.sh", "2048"] } } } }
            """);
        await Write("/mnt/sdcard/ROMS/Ports/Crash Test.sh", "#!/bin/sh\n");
    }

    [Fact]
    public async Task Reports_bios_states_and_matching_ports()
    {
        await SetUpCard();

        var report = await _check.CheckAsync("crash test racing", "PS1", Ct);

        Assert.Equal("Sony PlayStation", report.System!.Name);
        Assert.Equal(
            [BiosState.Correct, BiosState.WrongHash, BiosState.PresentNoHash, BiosState.Missing],
            report.System.Bios.Select(bios => bios.State));
        var port = Assert.Single(report.Ports);
        Assert.Equal("Crash Test: Racing", port.Title);
        Assert.True(port.Installed);
        Assert.Contains("card", report.PortSource);
        Assert.Equal("Anbernic RG40XX-H", report.Model);
        Assert.Equal(["mmc", "sdcard"], report.FreeBytes.Keys);
    }

    [Fact]
    public async Task Without_a_system_says_how_to_get_bios_status()
    {
        await SetUpCard();

        var report = await _check.CheckAsync("2048", null, Ct);

        Assert.Null(report.System);
        Assert.Contains("system", report.SystemNote);
        Assert.False(Assert.Single(report.Ports).Installed);
    }

    [Fact]
    public async Task An_unknown_system_lists_the_known_ones()
    {
        await SetUpCard();

        var report = await _check.CheckAsync("2048", "Amiga", Ct);

        Assert.Null(report.System);
        Assert.Contains("Sony PlayStation", report.SystemNote);
    }
}
