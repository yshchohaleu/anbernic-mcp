using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Reading;
using AnbernicMcp.Removal;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class UsbEditRemoveTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Settings = "/mnt/mmc/MUOS/pickles/settings/example.ini";
    private const string Ps = "/mnt/mmc/ROMS/PS";

    private static readonly DevicePath SettingsPath = DevicePath.Of("mmc", "MUOS/pickles/settings/example.ini");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Every change over the cable.</summary>
    private sealed class Cable(ContainerUsb usb, DashboardClient client, BackupStore store) : IChangeRouter
    {
        public async Task<Route> ChooseAsync(
            IReadOnlyList<DevicePath> footprint, bool readOverUsb, CancellationToken ct) =>
            new(new UsbWriter((await usb.OpenAsync(ct))!, client, store), OverUsb: true, WhyNotUsb: null);
    }

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-usbedit").FullName;
    private readonly ContainerUsb _usb = new(dashboard);
    // Never unlocked: the dashboard is only read.
    private readonly DashboardClient _client = new(dashboard.BaseUrl);
    private BackupStore _store = null!;
    private PendingChanges _changes = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _store = new BackupStore(_pc, TimeProvider.System);
        _changes = new PendingChanges(
            TimeProvider.System, new Cable(_usb, _client, _store), new DashboardReaders(_client));
        await Card($"{Ps}/x.chd", "x");
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private async Task<string?> OnCard(string path) =>
        await dashboard.ReadFileAsync(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private async Task<string> Names(string folder) =>
        (await dashboard.ExecAsync($"find '{folder}' -mindepth 1 -maxdepth 1 -printf '%f\\n' | sort")).Trim();

    private async Task<string> PartFiles() =>
        (await dashboard.ExecAsync("find /mnt/mmc /mnt/sdcard -name '*.part'")).Trim();

    private async Task<UsbWriter> Writer() => new((await _usb.OpenAsync(Ct))!, _client, _store);

    private Task<string> Apply(PlannedChange change) => _changes.ApplyAsync(change.Id, change.Summary, null, Ct);

    private EditPlanner Editor() =>
        new(new DashboardReaders(_client), new DeviceState(_client, TimeProvider.System), _changes);

    private RemovalPlanner Remover() =>
        new(new DashboardReaders(_client), new DeviceState(_client, TimeProvider.System), _store, _changes);

    private string Replaced() => Assert.Single(Directory.GetDirectories(Path.Combine(_pc, "replaced")));

    private async Task<AnbernicException> EditFails()
    {
        await Card(Settings, "a = 1\n");
        await using var writer = await Writer();
        return await Assert.ThrowsAsync<AnbernicException>(
            () => writer.ReplaceAsync(SettingsPath, "a = 2\n"u8.ToArray(), Ct));
    }

    [Fact]
    public async Task An_edit_goes_without_the_code()
    {
        await Card(Settings, "a = 1\n");

        var result = await Apply(await Editor().PlanAsync(SettingsPath, [new("a = 1", "a = 2")], Ct));

        Assert.EndsWith("Done over the USB cable.", result);
        Assert.Equal("a = 2\n", await OnCard(Settings));
        Assert.Equal("", await PartFiles());
        Assert.Equal("a = 1\n", await File.ReadAllTextAsync(
            Path.Combine(Replaced(), "mmc", "MUOS", "pickles", "settings", "example.ini"), Ct));
    }

    [Fact]
    public async Task A_new_file_goes_into_a_folder_that_is_not_there_yet()
    {
        var file = DevicePath.Of("mmc", "MUOS/info/override/PS/Crash.cfg");

        await Apply(await Editor().PlanAsync(file, [new("", "b = 1\n")], Ct));

        Assert.Equal("b = 1\n", await OnCard("/mnt/mmc/MUOS/info/override/PS/Crash.cfg"));
        Assert.Equal("", await PartFiles());
    }

    [Fact]
    public async Task An_edit_keeps_the_name_the_card_has()
    {
        await Card($"{Ps}/A.CFG", "old");
        await using var writer = await Writer();

        await writer.ReplaceAsync(DevicePath.Of("mmc", "ROMS/PS/a.cfg"), "new"u8.ToArray(), Ct);

        Assert.Equal("A.CFG\nx.chd", await Names(Ps));
        Assert.Equal("new", await OnCard($"{Ps}/A.CFG"));
    }

    [Fact]
    public async Task A_part_that_differs_is_not_put_in_place()
    {
        // The same length, so only the contents can tell.
        _usb.Sent = bytes =>
        {
            var changed = bytes.ToArray();
            if (changed.Length > 1) changed[0] ^= 1;
            return changed;
        };

        var error = await EditFails();

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.StartsWith("Nothing on the handheld was changed.", error.Message);
        Assert.Equal("a = 1\n", await OnCard(Settings));
        Assert.Equal("", await PartFiles());
    }

    [Fact]
    public async Task A_failure_before_the_old_file_goes_changes_nothing()
    {
        _usb.Before = (operation, path) =>
        {
            if (operation == "delete" && path.Name == "example.ini")
                throw new AnbernicException(ErrorKind.Unavailable, "The cable came out.");
        };

        var error = await EditFails();

        Assert.StartsWith("Nothing on the handheld was changed. The cable came out.", error.Message);
        Assert.Equal("a = 1\n", await OnCard(Settings));
        Assert.Equal("", await PartFiles());
    }

    [Fact]
    public async Task An_edit_that_stops_after_the_old_file_went_says_where_both_are()
    {
        _usb.Before = (operation, _) =>
        {
            if (operation == "rename") throw new AnbernicException(ErrorKind.Unavailable, "The cable came out.");
        };

        var error = await EditFails();

        var part = await PartFiles();
        Assert.Equal(
            $"The edit stopped after the old file was removed. The cable came out. The old file is on this PC in " +
            $"{Replaced()}; the new one is on the card as {part[(part.LastIndexOf('/') + 1)..]}. Plan it again.",
            error.Message);
        Assert.Equal("a = 2\n", await OnCard(part));
    }

    [Fact]
    public async Task A_removal_goes_without_the_code()
    {
        await Card($"{Ps}/Game.m3u", "Game/d.chd\n");
        await Card($"{Ps}/Game/d.chd", "disc");

        var result = await Apply(
            await Remover().PlanAsync("mmc", ["ROMS/PS/Game.m3u", "ROMS/PS/Game"], keepCopy: true, Ct));

        Assert.EndsWith("Done over the USB cable.", result);
        Assert.Equal("x.chd", await Names(Ps));
    }

    [Fact]
    public async Task A_removal_takes_a_half_file_with_its_folder()
    {
        await Card($"{Ps}/Game/d.chd", "disc");
        await Card($"{Ps}/Game/.anbernic-ffffffffffff-0.part", "cut");
        _usb.Lose(DevicePath.Of("mmc", "ROMS/PS/Game/.anbernic-ffffffffffff-0.part"));

        await Apply(await Remover().PlanAsync("mmc", ["ROMS/PS/Game"], keepCopy: false, Ct));

        Assert.Equal("x.chd", await Names(Ps));
    }

    [Fact]
    public async Task A_folder_with_something_new_in_it_is_kept()
    {
        await Card($"{Ps}/Game/d.chd", "disc");
        _usb.Meanwhile = async (operation, path) =>
        {
            if (operation == "delete" && path.Name == "d.chd") await Card($"{Ps}/Game/new.chd", "new");
        };

        var result = await Apply(await Remover().PlanAsync("mmc", ["ROMS/PS/Game"], keepCopy: false, Ct));

        Assert.Contains("Folders left in place, because something is still in them: mmc/ROMS/PS/Game.", result);
        Assert.Equal("new", await OnCard($"{Ps}/Game/new.chd"));
    }

    [Fact]
    public async Task A_file_the_cable_does_not_see_is_not_reported_removed()
    {
        await Card($"{Ps}/a.chd", "a");
        _usb.Lose(DevicePath.Of("mmc", "ROMS/PS/a.chd"));
        var change = await Remover().PlanAsync("mmc", ["ROMS/PS/a.chd"], keepCopy: false, Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Contains("mmc/ROMS/PS/a.chd is still on the handheld", error.Message);
        Assert.Equal("a", await OnCard($"{Ps}/a.chd"));
    }

    [Theory]
    [InlineData("system", "share/info/config/a.cfg", "only what is on a card is removed.")]
    [InlineData("boot", "a.txt", "only what is on a card is removed.")]
    [InlineData("usb", "games/a.txt", "the cable reaches only the cards.")]
    [InlineData("mmc", "ROMS", "it is one of the card's main folders.")]
    public async Task Refuses_what_the_dashboard_refuses(string root, string path, string why)
    {
        var target = DevicePath.Of(root, path);
        await using var writer = await Writer();

        var error = await Assert.ThrowsAsync<AnbernicException>(() => writer.RemoveEmptyFolderAsync(target, Ct));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Equal($"Refusing to remove {target}: {why}", error.Message);
        if (root != "mmc")
            Assert.Equal(ErrorKind.Refused,
                (await Assert.ThrowsAsync<AnbernicException>(() => writer.RemoveFileAsync(target, Ct))).Kind);
        Assert.Empty(_usb.Log);
    }
}
