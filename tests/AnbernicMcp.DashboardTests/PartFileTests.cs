using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Files;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;
using AnbernicMcp.Saves;

namespace AnbernicMcp.DashboardTests;

/// <summary>What a copy over USB that was cut off leaves behind, met by everything else.</summary>
[Collection("dashboard")]
public class PartFileTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Part = ".anbernic-0123456789ab-0.part";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-part").FullName;
    private DashboardClient _client = null!;
    private BackupStore _store = null!;
    private DeviceWriter _writer = null!;
    private PendingChanges _changes = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
        _store = new BackupStore(Path.Combine(_pc, "backups"), TimeProvider.System);
        _writer = new DeviceWriter(_client, _store);
        _changes = new PendingChanges(TimeProvider.System, new DashboardRoute(_writer), new DashboardReaders(_client));
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private async Task<string?> OnCard(string path) =>
        await dashboard.ReadFileAsync(path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private Task<string> Apply(PlannedChange change) => _changes.ApplyAsync(change.Id, change.Summary, null, Ct);

    [Fact]
    public async Task A_cut_off_usb_copy_does_not_stop_the_wifi_one()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd", "x");
        await Card($"/mnt/mmc/ROMS/PS/{Part}", "cut");
        var disc = Path.Combine(_pc, "d1.chd");
        await File.WriteAllTextAsync(disc, "first disc", Ct);
        var layout = new CardLayout();
        var planner = new InstallPlanner(new DashboardReaders(_client), layout,
            Parts.Catalogues(_client, layout, _pc), new BiosInspector(layout), _writer, _changes);

        await Apply(await planner.PlanAsync(
            new InstallRequest("PS1", "Crash", [disc], "mmc", null, false, []), Ct));

        Assert.Equal("first disc", await OnCard("/mnt/mmc/ROMS/PS/d1.chd"));
        Assert.Null(await OnCard($"/mnt/mmc/ROMS/PS/{Part}"));
    }

    [Fact]
    public async Task An_edit_removes_part_files_beside_it()
    {
        const string folder = "/mnt/mmc/MUOS/pickles/settings";
        await Card($"{folder}/example.ini", "a = 1\n");
        await Card($"{folder}/{Part}", "cut");
        await Card($"{folder}/.keep.part", "not ours");
        var planner = new EditPlanner(new DashboardReaders(_client), Parts.Menus(_client), _changes);

        await Apply(await planner.PlanAsync(
            DevicePath.Of("mmc", "MUOS/pickles/settings/example.ini"), [new Replacement("a = 1", "a = 2")], Ct));

        Assert.Equal("a = 2\n", await OnCard($"{folder}/example.ini"));
        Assert.Null(await OnCard($"{folder}/{Part}"));
        Assert.Equal("not ours", await OnCard($"{folder}/.keep.part"));
    }

    [Fact]
    public async Task Part_files_count_as_room()
    {
        await Card($"/mnt/mmc/ROMS/PS/{Part}", "cut");
        await Card($"/mnt/mmc/ROMS/GBA/{Part}", "elsewhere");

        var size = await _writer.LeftoverBytesAsync(
            new DashboardReader(_client), "mmc", [DevicePath.Of("mmc", "ROMS/PS")], Ct);

        Assert.Equal(3, size);
    }

    [Fact]
    public async Task A_file_set_aside_over_usb_is_not_backed_up()
    {
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save a");
        await Card("/mnt/mmc/MUOS/save/file/.anbernic-0123456789ab-0-a.srm.old", "the save before");
        var saves = new SaveBackups(
            new DashboardReaders(_client), new CardLayout(), Parts.Menus(_client),
            _store, _changes, TimeProvider.System);

        var backup = await saves.CreateAsync(null, Ct);

        Assert.Equal(1, backup.Files);
    }

    [Fact]
    public async Task Part_files_are_not_backed_up()
    {
        await Card("/mnt/mmc/MUOS/save/file/a.srm", "save a");
        await Card($"/mnt/mmc/MUOS/save/file/{Part}", "cut");
        var saves = new SaveBackups(
            new DashboardReaders(_client), new CardLayout(), Parts.Menus(_client),
            _store, _changes, TimeProvider.System);

        var backup = await saves.CreateAsync(null, Ct);

        Assert.Equal(1, backup.Files);
    }
}
