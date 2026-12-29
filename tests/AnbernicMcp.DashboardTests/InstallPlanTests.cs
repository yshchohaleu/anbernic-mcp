using System.Security.Cryptography;
using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class InstallPlanTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-install").FullName;
    private DashboardClient _client = null!;
    private InstallPlanner _planner = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
        var layout = new CardLayout();
        var cards = new DashboardReaders(_client);
        var writer = new DeviceWriter(
            _client, new BackupStore(Path.Combine(_pc, "backups"), TimeProvider.System));
        _planner = new InstallPlanner(cards, layout, Parts.Catalogues(_client, layout, _pc),
            new BiosInspector(layout), writer,
            new PendingChanges(TimeProvider.System, new DashboardRoute(writer), cards));
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private string Pc(string name, string text = "data")
    {
        var path = Path.GetFullPath(Path.Combine(_pc, name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Big(string name, long length)
    {
        var path = Path.GetFullPath(Path.Combine(_pc, name));
        using var file = File.Create(path);
        file.SetLength(length);
        return path;
    }

    private Task Card(string path, string text = "data") => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private static string Md5(string text) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    private Task<PlannedChange> Plan(
        string[] files, string title = "Crash", string? card = null, string? folder = null,
        bool overwrite = false, string[]? bios = null, string system = "PS1") =>
        _planner.PlanAsync(new InstallRequest(system, title, files, card, folder, overwrite, bios ?? []), Ct);

    private async Task<AnbernicException> Fails(Task<PlannedChange> plan) =>
        await Assert.ThrowsAsync<AnbernicException>(() => plan);

    [Fact]
    public async Task New_game_goes_to_sd2_and_the_existing_mapped_folder()
    {
        await Card("/mnt/sdcard/ROMS/PSX/other.chd");

        var change = await Plan([Pc("crash.chd")]);

        Assert.Equal("Install Crash: 1 file (4 B) to sdcard/ROMS/PSX, replaces nothing", change.Summary);
        Assert.Contains(change.Details, line => line.StartsWith("copy sdcard/ROMS/PSX/crash.chd"));
    }

    [Fact]
    public async Task Card_with_most_files_in_that_system_wins()
    {
        await Card("/mnt/mmc/ROMS/PS/a.chd");
        await Card("/mnt/mmc/ROMS/PS/b.chd");
        await Card("/mnt/sdcard/ROMS/PSX/c.chd");

        var change = await Plan([Pc("crash.chd")]);

        Assert.Contains(change.Details, line => line.StartsWith("copy mmc/ROMS/PS/crash.chd"));
    }

    [Fact]
    public async Task No_mapped_folder_lists_the_accepted_names()
    {
        await Card("/mnt/mmc/ROMS/SegaCD/a.chd");

        var error = await Fails(Plan([Pc("crash.chd")]));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
        Assert.Contains("ps, psx", error.Message);
    }

    [Fact]
    public async Task A_chosen_folder_must_belong_to_the_system()
    {
        var wrong = await Fails(Plan([Pc("crash.chd")], folder: "SegaCD"));
        var change = await Plan([Pc("crash.chd")], folder: "PS", card: "mmc");

        Assert.Equal(ErrorKind.Invalid, wrong.Kind);
        Assert.Contains(change.Details, line => line.StartsWith("copy mmc/ROMS/PS/crash.chd"));
    }

    [Fact]
    public async Task An_unknown_card_or_system_is_refused()
    {
        var card = await Fails(Plan([Pc("crash.chd")], card: "usb"));
        var system = await Fails(Plan([Pc("crash.chd")], system: "Amiga"));

        Assert.Equal(ErrorKind.NotFound, card.Kind);
        Assert.Equal(ErrorKind.Invalid, system.Kind);
    }

    [Fact]
    public async Task Same_size_is_skipped_and_different_size_needs_overwrite()
    {
        await Card("/mnt/mmc/ROMS/PS/disc.bin", "data");
        await Card("/mnt/mmc/ROMS/PS/disc.cue", "old");
        Pc("disc.bin", "data");
        var cue = Pc("disc.cue", "FILE \"disc.bin\" BINARY\n");

        var refused = await Fails(Plan([cue]));
        var change = await Plan([cue], overwrite: true);

        Assert.Equal(ErrorKind.Refused, refused.Kind);
        Assert.Contains("disc.cue", refused.Message);
        Assert.DoesNotContain("disc.bin", refused.Message);
        Assert.Contains(change.Details, line => line.StartsWith("skip mmc/ROMS/PS/disc.bin"));
        Assert.Contains(change.Details, line => line.StartsWith("replace mmc/ROMS/PS/disc.cue"));
        Assert.EndsWith("replaces 1 file", change.Summary);
    }

    [Fact]
    public async Task Existing_file_in_other_case_counts_as_existing()
    {
        await Card("/mnt/mmc/ROMS/PS/CRASH.CHD", "data");

        var error = await Fails(Plan([Pc("crash.chd", "longer data")]));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("CRASH.CHD", error.Message);
    }

    [Fact]
    public async Task Nothing_to_copy_is_said()
    {
        await Card("/mnt/mmc/ROMS/PS/crash.chd", "data");

        var error = await Fails(Plan([Pc("crash.chd", "data")]));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("already", error.Message);
        Assert.Contains("overwrite", error.Message);
    }

    [Fact]
    public async Task Two_sources_with_one_name_are_refused()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");
        var first = Pc("one/Track 01.bin");
        var second = Pc("two/track 01.BIN");

        var error = await Fails(Plan([first, second]));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
        Assert.Contains(first, error.Message);
        Assert.Contains(second, error.Message);
    }

    [Theory]
    [InlineData("Disc: One")]
    [InlineData(".hidden")]
    [InlineData("a\nb")]
    [InlineData("Trailing.")]
    [InlineData("")]
    public async Task Title_the_card_cannot_hold_is_refused(string title)
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");

        var error = await Fails(Plan([Pc("crash.chd")], title));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
    }

    [Fact]
    public async Task A_file_name_too_long_for_the_card_is_refused()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Linux file systems cannot hold a name of over 255 bytes.");
        await Card("/mnt/mmc/ROMS/PS/x.chd");

        // 90 characters, but 270 bytes.
        var error = await Fails(Plan([Pc(new string('\u20AC', 90) + ".chd")]));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
    }

    [Fact]
    public async Task A_title_over_100_characters_is_refused()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");

        Assert.Equal(ErrorKind.Invalid, (await Fails(Plan([Pc("crash.chd")], new string('a', 101)))).Kind);
    }

    [Fact]
    public async Task A_missing_source_file_is_named()
    {
        var error = await Fails(Plan([Path.Combine(_pc, "gone.chd")]));

        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Contains("gone.chd", error.Message);
    }

    [Fact]
    public async Task A_cue_given_with_its_tracks_is_one_disc()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");
        var track = Pc("disc.bin");
        var cue = Pc("disc.cue", "FILE \"disc.bin\" BINARY\n");

        var change = await Plan([cue, track]);

        Assert.DoesNotContain(change.Details, line => line.Contains(".m3u"));
        Assert.StartsWith("Install Crash: 2 files", change.Summary);
    }

    [Fact]
    public async Task A_link_to_nothing_is_a_missing_file()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs extra rights on Windows.");
        await Card("/mnt/mmc/ROMS/PS/x.chd");
        var link = Path.Combine(_pc, "gone.chd");
        File.CreateSymbolicLink(link, Path.Combine(_pc, "moved-away.chd"));

        var error = await Fails(Plan([link]));

        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Contains($"There is no file {link}", error.Message);
    }

    [Fact]
    public async Task A_track_goes_to_the_card_as_the_cue_spells_it()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");
        var track = Pc("game.bin");
        var cue = Pc("game.cue", "FILE \"GAME.BIN\" BINARY\n");

        var change = await Plan([track, cue]);

        var bin = Assert.Single(change.Details,
            line => line.StartsWith("copy ") && line.Contains(".bin", StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith("copy mmc/ROMS/PS/GAME.BIN ", bin);
    }

    [Fact]
    public async Task Files_that_differ_only_in_case_are_not_merged()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has one file where names differ only in case.");
        await Card("/mnt/mmc/ROMS/PS/x.chd");

        var error = await Fails(Plan([Pc("Crash.chd", "one"), Pc("crash.chd", "other")]));

        Assert.Equal(ErrorKind.Invalid, error.Kind);
        Assert.Contains("same name", error.Message);
    }

    [Fact]
    public async Task A_playlist_with_another_order_is_not_taken_as_installed()
    {
        await Card("/mnt/mmc/ROMS/PS/Crash.m3u", "b.chd\na.chd\n");
        await Card("/mnt/mmc/ROMS/PS/a.chd", "data");
        await Card("/mnt/mmc/ROMS/PS/b.chd", "data");

        var error = await Fails(Plan([Pc("a.chd"), Pc("b.chd")]));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("Crash.m3u", error.Message);
    }

    [Fact]
    public async Task Bios_file_is_matched_by_hash_then_name()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");
        await Card("/mnt/mmc/MUOS/info/manifest/core.json", $$"""
            { "Sony PlayStation": { "friendly": ["ps1"], "bios": [
              { "file": "scph101.bin", "hash": "{{Md5("good")}}" },
              { "file": "scph7001.bin", "hash": "{{Md5("other")}}" } ] } }
            """);

        var change = await Plan([Pc("crash.chd")], bios: [Pc("anything.rom", "good"), Pc("SCPH7001.BIN", "wrong")]);
        var unknown = await Fails(Plan([Pc("crash.chd")], bios: [Pc("readme.txt", "no")]));

        Assert.Contains(change.Details, line => line.StartsWith("copy mmc/MUOS/bios/scph101.bin"));
        Assert.Contains(change.Details, line => line.StartsWith("copy mmc/MUOS/bios/scph7001.bin"));
        Assert.Contains("BIOS scph101.bin: missing", change.Details);
        var warning = Assert.Single(change.Details, line => line.StartsWith("warning:"));
        Assert.Contains("SCPH7001.BIN", warning);
        Assert.Contains("adds 2 BIOS files", change.Summary);
        Assert.Equal(ErrorKind.Invalid, unknown.Kind);
    }

    [Fact]
    public async Task A_wrong_bios_of_the_same_size_is_not_taken_as_installed()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");
        await Card("/mnt/mmc/MUOS/bios/scph101.bin", "bad!");
        await Card("/mnt/mmc/MUOS/info/manifest/core.json", $$"""
            { "Sony PlayStation": { "friendly": ["ps1"], "bios": [ { "file": "scph101.bin", "hash": "{{Md5("good")}}" } ] } }
            """);

        var error = await Fails(Plan([Pc("crash.chd")], bios: [Pc("scph101.bin", "good")]));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("scph101.bin", error.Message);
    }

    [Fact]
    public async Task Summary_reads_like_the_spec()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");
        const long disc = 445 * 1024 * 1024;

        var change = await Plan(
            [Big("d1.chd", disc), Big("d2.chd", disc), Big("d3.chd", disc)], "Final Fantasy VII", card: "mmc");

        Assert.Equal("Install Final Fantasy VII: 4 files (1.3 GB) to mmc/ROMS/PS, replaces nothing", change.Summary);
        Assert.Contains("playlist: d1.chd, d2.chd, d3.chd", change.Details);
    }

    [Fact]
    public async Task Not_enough_room_is_refused()
    {
        await Card("/mnt/sdcard/ROMS/PS/x.chd");
        var free = (await _client.BrowseAsync(DevicePath.Of("sdcard"), Ct))!.FreeBytes;
        Assert.SkipWhen(free > 4L * 1024 * 1024 * 1024, "The pretend card is too large to overfill.");

        var error = await Fails(Plan([Big("huge.chd", free + 1)], card: "sdcard"));

        Assert.Equal(ErrorKind.NoSpace, error.Kind);
    }

    [Fact]
    public async Task Overwrite_replaces_a_same_size_file_that_differs()
    {
        await Card("/mnt/mmc/ROMS/PS/game.chd", "data");
        await Card("/mnt/mmc/ROMS/PS/same.chd", "data");

        var change = await Plan([Pc("game.chd", "DATA"), Pc("same.chd", "data")], overwrite: true);

        Assert.Contains(change.Details, line => line.StartsWith("replace mmc/ROMS/PS/game.chd"));
        Assert.Contains(change.Details, line => line.StartsWith("skip mmc/ROMS/PS/same.chd"));
    }

    [Fact]
    public async Task A_cue_of_the_same_size_is_compared_by_content()
    {
        await Card("/mnt/mmc/ROMS/PS/disc.bin", "data");
        await Card("/mnt/mmc/ROMS/PS/disc.cue", "FILE \"DISC.bin\" BINARY\n");
        Pc("disc.bin", "data");

        var error = await Fails(Plan([Pc("disc.cue", "FILE \"disc.bin\" BINARY\n")]));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("disc.cue", error.Message);
    }

    [Fact]
    public async Task A_companion_file_is_not_a_disc()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");
        Pc("disc.bin");

        var change = await Plan([Pc("disc.cue", "FILE \"disc.bin\" BINARY\n"), Pc("disc.sbi")]);

        Assert.DoesNotContain(change.Details, line => line.Contains(".m3u"));
        Assert.Contains(change.Details, line => line.StartsWith("copy mmc/ROMS/PS/disc.sbi"));
    }

    [Fact]
    public async Task Their_own_playlist_is_used_instead_of_a_new_one()
    {
        await Card("/mnt/mmc/ROMS/PS/x.chd");

        var change = await Plan([Pc("a.chd"), Pc("b.chd"), Pc("Set.m3u", "a.chd\nb.chd\n")]);

        Assert.DoesNotContain(change.Details, line => line.Contains("Crash.m3u"));
        Assert.DoesNotContain(change.Details, line => line.StartsWith("playlist:"));
        Assert.Contains(change.Details, line => line.StartsWith("copy mmc/ROMS/PS/Set.m3u"));
    }
}
