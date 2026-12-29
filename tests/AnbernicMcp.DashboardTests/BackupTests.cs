using System.Security.Cryptography;
using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;
using AnbernicMcp.Saves;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class BackupTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Frozen : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-saves").FullName;
    private DashboardClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private SaveBackups Backups(DashboardClient? client = null, TimeProvider? time = null)
    {
        client ??= _client;
        time ??= TimeProvider.System;
        var store = new BackupStore(_pc, time);
        var cards = new DashboardReaders(client);
        return new SaveBackups(cards, new CardLayout(), new DeviceState(client, time), store,
            new PendingChanges(time, new DashboardRoute(new DeviceWriter(client, store)), cards), time);
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private string Kept(string backup, params string[] path) => Path.Combine([_pc, "saves", backup, .. path]);

    private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task SomeSaves()
    {
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save a");
        await Card("/mnt/mmc/MUOS/pickles/sram/b.srm", "save b");
        await Card("/mnt/mmc/MUOS/pickles/state/core/c.state", "state c");
    }

    [Fact]
    public async Task Copies_all_three_save_folders_with_hashes()
    {
        await SomeSaves();
        await Card("/mnt/mmc/MUOS/pickles/settings/not-a-save.ini", "x");

        var backup = await Backups().CreateAsync(null, Ct);

        Assert.Equal(3, backup.Files);
        Assert.Equal("save a".Length + "save b".Length + "state c".Length, backup.Bytes);
        Assert.False(backup.GameWasRunning);
        Assert.Equal("state c",
            await File.ReadAllTextAsync(Kept(backup.Name, "mmc", "MUOS", "pickles", "state", "core", "c.state"), Ct));
        var manifest = SaveBackups.ReadManifest(Path.Combine(_pc, "saves", backup.Name));
        var first = Assert.Single(manifest!.Files, file => file.Path == "MUOS/save/file/a.srm");
        Assert.Equal("mmc", first.Root);
        Assert.Equal(Sha256("save a"), first.Sha256);
        Assert.Equal([backup], Backups().List());
    }

    [Fact]
    public async Task Takes_each_location_from_the_card_the_device_uses()
    {
        await SomeSaves();
        await Card("/mnt/sdcard/MUOS/pickles/sram/d.srm", "save d");

        var backup = await Backups().CreateAsync(null, Ct);

        var files = SaveBackups.ReadManifest(Path.Combine(_pc, "saves", backup.Name))!
            .Files.Select(file => $"{file.Root}/{file.Path}").Order();
        Assert.Equal(["mmc/MUOS/save/file/a.srm", "sdcard/MUOS/pickles/sram/d.srm"], files);
    }

    [Fact]
    public async Task Interrupted_backup_is_not_listed()
    {
        await SomeSaves();
        var downloads = 0;
        using var flaky = new DashboardClient(dashboard.BaseUrl, new DroppingHandler(
            request => request.RequestUri!.AbsolutePath.Contains("/download/") && ++downloads == 2));

        await Assert.ThrowsAsync<AnbernicException>(() => Backups(flaky).CreateAsync(null, Ct));

        Assert.Empty(Backups().List());
        var left = Assert.Single(Directory.GetDirectories(Path.Combine(_pc, "saves")));
        Assert.EndsWith(".partial", left);
    }

    [Fact]
    public async Task Two_backups_in_one_second_get_different_names()
    {
        await SomeSaves();
        var backups = Backups(time: new Frozen());

        var first = await backups.CreateAsync(null, Ct);
        var second = await backups.CreateAsync(null, Ct);

        Assert.Equal("2026-03-04_050607", first.Name);
        Assert.Equal("2026-03-04_050607-2", second.Name);
        Assert.Equal(2, backups.List().Count);
    }

    [Fact]
    public async Task Warns_when_a_game_is_running()
    {
        await SomeSaves();
        await dashboard.SetRunningAsync("retroarch", "Crash");
        await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);

        var backup = await Backups().CreateAsync(null, Ct);

        Assert.True(backup.GameWasRunning);
    }
}
