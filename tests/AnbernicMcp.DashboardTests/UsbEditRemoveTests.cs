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
    private const string SettingsFolder = "/mnt/mmc/MUOS/pickles/settings";
    private const string Settings = $"{SettingsFolder}/example.ini";
    private const string Ps = "/mnt/mmc/ROMS/PS";

    private static readonly DevicePath SettingsPath = DevicePath.Of("mmc", "MUOS/pickles/settings/example.ini");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
            TimeProvider.System, new CableRoute(_usb, _client, _store), new DashboardReaders(_client));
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

    // The files under the server's own names: what arrived and what was set aside.
    private async Task<string> OwnFiles(string folder) =>
        (await dashboard.ExecAsync($"find '{folder}' -name '.anbernic-*' | sort")).Trim();

    private async Task<string> SetAside() =>
        (await dashboard.ExecAsync($"find '{SettingsFolder}' -name '.anbernic-*.old'")).Trim();

    private async Task<UsbWriter> Writer() =>
        new((await _usb.OpenAsync(Ct))!, Parts.Wifi(_client), _client, _store);

    private Task<string> Apply(PlannedChange change) => _changes.ApplyAsync(change.Id, change.Summary, null, Ct);

    private EditPlanner Editor() => new(new DashboardReaders(_client), Parts.Menus(_client), _changes);

    private RemovalPlanner Remover() =>
        new(new DashboardReaders(_client), Parts.Menus(_client), _store, _changes);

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
    public async Task A_failure_setting_the_old_file_aside_changes_nothing()
    {
        _usb.Before = (operation, path) =>
        {
            if (operation == "rename" && path.Name == "example.ini")
                throw new AnbernicException(ErrorKind.Unavailable, "The handheld said no.");
        };

        var error = await EditFails();

        Assert.StartsWith("Nothing on the handheld was changed. The handheld said no.", error.Message);
        Assert.Equal("a = 1\n", await OnCard(Settings));
        Assert.Equal("", await OwnFiles(SettingsFolder));
    }

    [Fact]
    public async Task A_new_file_that_cannot_be_named_leaves_the_old_one_in_its_place()
    {
        _usb.Before = (operation, path) =>
        {
            if (operation == "rename" && path.Name.EndsWith(".part"))
                throw new AnbernicException(ErrorKind.Unavailable, "The handheld said no.");
        };

        var error = await EditFails();

        Assert.StartsWith("Nothing on the handheld was changed. The handheld said no.", error.Message);
        Assert.Equal("a = 1\n", await OnCard(Settings));
        Assert.Equal("", await OwnFiles(SettingsFolder));
    }

    // The library drops the handheld's answer to a rename, so a refused one looks like a done one.
    [Theory]
    [InlineData("example.ini")]
    [InlineData(".part")]
    public async Task A_rename_the_handheld_does_not_do_is_not_reported_done(string ignored)
    {
        _usb.Ignores = (operation, path) => operation == "rename" && path.Name.EndsWith(ignored);

        var error = await EditFails();

        Assert.StartsWith("Nothing on the handheld was changed. The handheld did not rename mmc/", error.Message);
        Assert.Equal("a = 1\n", await OnCard(Settings));
        Assert.Equal("", await OwnFiles(SettingsFolder));
    }

    [Fact]
    public async Task A_rename_done_but_reported_failed_counts_as_done()
    {
        await Card(Settings, "a = 1\n");
        _usb.After = (operation, _) =>
        {
            if (operation == "rename") throw new AnbernicException(ErrorKind.Unavailable, "The answer was lost.");
        };
        await using var writer = await Writer();

        await writer.ReplaceAsync(SettingsPath, "a = 2\n"u8.ToArray(), Ct);

        Assert.Equal("a = 2\n", await OnCard(Settings));
        Assert.Equal("", await OwnFiles(SettingsFolder));
    }

    [Fact]
    public async Task An_edit_cut_off_between_the_renames_leaves_both_files_and_says_where()
    {
        var pulled = false;
        _usb.Before = (operation, path) =>
        {
            pulled |= operation == "rename" && path.Name.EndsWith(".part");
            if (pulled) throw new AnbernicException(ErrorKind.Unavailable, "The cable came out.");
        };

        var error = await EditFails();

        var aside = await SetAside();
        var part = (await PartFiles());
        Assert.Equal(
            "The edit stopped part way. The cable came out. mmc/MUOS/pickles/settings/example.ini is not in its " +
            $"place: on the card the old file is {aside[(aside.LastIndexOf('/') + 1)..]} and the new one " +
            $"{part[(part.LastIndexOf('/') + 1)..]}. A copy of the old file is on this PC in {Replaced()}.",
            error.Message);
        Assert.Null(await OnCard(Settings));
        Assert.Equal("a = 1\n", await OnCard(aside));
        Assert.Equal("a = 2\n", await OnCard(part));
    }

    // A call the library has not answered can still be carried out later.
    [Theory]
    [InlineData("example.ini", "moved", null)]
    [InlineData(".part", "replaced", "a = 2\n")]
    public async Task A_rename_with_no_answer_loses_nothing_when_it_happens_later(
        string stuck, string said, string? inPlace)
    {
        _usb.Stuck = (operation, path) => operation == "rename" && path.Name.EndsWith(stuck);

        var error = await EditFails();
        await _usb.AnswerAsync();

        Assert.StartsWith("The edit stopped part way.", error.Message);
        Assert.Contains(
            $"It could not be told whether mmc/MUOS/pickles/settings/example.ini was {said}", error.Message);
        Assert.Equal("a = 1\n", await OnCard(await SetAside()));
        Assert.Equal(inPlace, await OnCard(Settings));
    }

    [Fact]
    public async Task An_old_copy_that_cannot_be_removed_is_told_about()
    {
        await Card(Settings, "a = 1\n");
        _usb.Before = (operation, path) =>
        {
            if (operation == "delete" && path.Name.EndsWith(".old"))
                throw new AnbernicException(ErrorKind.Unavailable, "The handheld said no.");
        };

        var result = await Apply(await Editor().PlanAsync(SettingsPath, [new("a = 1", "a = 2")], Ct));

        var aside = await SetAside();
        Assert.EndsWith(
            "Done over the USB cable. Old copies that could not be removed are still on the card, and can be " +
            $"deleted by hand: mmc/{aside["/mnt/mmc/".Length..]}.", result);
        Assert.Equal("a = 2\n", await OnCard(Settings));
        Assert.Equal("a = 1\n", await OnCard(aside));
    }

    [Fact]
    public async Task A_file_near_the_longest_path_can_still_be_edited()
    {
        var path = $"ROMS/PS/{new string('d', 100)}/{new string('n', 130)}.cfg";
        await Card($"/mnt/mmc/{path}", "old");
        await using var writer = await Writer();

        await writer.ReplaceAsync(DevicePath.Of("mmc", path), "new"u8.ToArray(), Ct);

        Assert.Equal("new", await OnCard($"/mnt/mmc/{path}"));
        Assert.Equal("", await OwnFiles(Ps));
    }

    [Fact]
    public async Task A_folder_is_not_moved_aside_for_a_file()
    {
        await Card($"{Ps}/Game/d.chd", "disc");
        await using var writer = await Writer();

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => writer.ReplaceAsync(DevicePath.Of("mmc", "ROMS/PS/Game"), "new"u8.ToArray(), Ct));

        Assert.StartsWith("Nothing on the handheld was changed. mmc/ROMS/PS/Game is a folder.", error.Message);
        Assert.Equal("disc", await OnCard($"{Ps}/Game/d.chd"));
    }

    [Fact]
    public async Task A_removal_with_no_answer_does_not_claim_the_file_stayed()
    {
        await Card($"{Ps}/a.chd", "a");
        _usb.Stuck = (operation, path) => operation == "delete" && path.Name == "a.chd";
        var change = await Remover().PlanAsync("mmc", ["ROMS/PS/a.chd"], keepCopy: false, Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Contains("It is not known whether mmc/ROMS/PS/a.chd was removed.", error.Message);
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

    // What Windows saw of a file before the handheld replaced it.
    private async Task SeenByWindows(DevicePath folder)
    {
        await using var cards = (await _usb.OpenAsync(Ct))!;
        await cards.ListAsync(folder, Ct);
    }

    // The copy is all that is left of it.
    [Fact]
    public async Task A_replaced_file_is_copied_whole_before_it_is_removed()
    {
        await Card($"{Ps}/Game.chd", "old");
        await SeenByWindows(DevicePath.Of("mmc", "ROMS/PS"));
        await Card($"{Ps}/Game.chd", "new and longer");
        var readers = new ThroughCable(_usb, _client);
        var changes = new PendingChanges(TimeProvider.System, new CableRoute(_usb, _client, _store), readers);
        var remover = new RemovalPlanner(readers, Parts.Menus(_client), _store, changes);

        var change = await remover.PlanAsync("mmc", ["ROMS/PS/Game.chd"], keepCopy: true, Ct);
        await changes.ApplyAsync(change.Id, change.Summary, null, Ct);

        var copy = Assert.Single(Directory.GetFiles(_pc, "Game.chd", SearchOption.AllDirectories));
        Assert.Equal("new and longer", await File.ReadAllTextAsync(copy, Ct));
        Assert.Equal("x.chd", await Names(Ps));
    }

    [Fact]
    public async Task An_edit_of_a_replaced_file_keeps_all_of_it()
    {
        await Card(Settings, "a = 1\n");
        await SeenByWindows(SettingsPath.Parent!);
        await Card(Settings, "a = 1\nb = 2\n");
        var readers = new ThroughCable(_usb, _client);
        var changes = new PendingChanges(TimeProvider.System, new CableRoute(_usb, _client, _store), readers);
        var editor = new EditPlanner(readers, Parts.Menus(_client), changes);

        var change = await editor.PlanAsync(SettingsPath, [new("a = 1", "a = 3")], Ct);
        await changes.ApplyAsync(change.Id, change.Summary, null, Ct);

        Assert.Equal("a = 3\nb = 2\n", await OnCard(Settings));
    }

    private sealed class Messages : IProgress<TransferProgress>
    {
        public List<string> Seen { get; } = [];

        public void Report(TransferProgress value) => Seen.Add(value.Message);
    }

    [Fact]
    public async Task A_removal_over_the_cable_says_not_to_unplug()
    {
        await Card($"{Ps}/a.chd", "a");
        var change = await Remover().PlanAsync("mmc", ["ROMS/PS/a.chd"], keepCopy: false, Ct);
        var messages = new Messages();

        await _changes.ApplyAsync(change.Id, change.Summary, messages, Ct);

        Assert.Equal("Removing a.chd over USB, do not unplug (1 of 1)", messages.Seen[^1]);
    }

    // Looking once for each file would take as long again as the files times the folder.
    [Fact]
    public async Task A_folder_is_looked_at_once_for_all_the_files_removed_from_it()
    {
        foreach (var number in Enumerable.Range(1, 5)) await Card($"{Ps}/Game/{number}.chd", "d");
        var change = await Remover().PlanAsync("mmc", ["ROMS/PS/Game"], keepCopy: false, Ct);
        var looked = 0;
        _usb.Before = (operation, path) =>
        {
            if (operation == "list" && path.Relative == "ROMS/PS/Game") looked++;
        };

        await Apply(change);

        // Once that the files are gone, and once that the folder is empty.
        Assert.Equal(2, looked);
    }

    [Fact]
    public async Task A_removal_that_stops_says_what_went()
    {
        foreach (var number in Enumerable.Range(1, 3)) await Card($"{Ps}/Game/{number}.chd", "d");
        _usb.Before = (operation, path) =>
        {
            if (operation == "delete" && path.Name == "2.chd")
                throw new AnbernicException(ErrorKind.Unavailable, "The handheld said no.");
        };
        var change = await Remover().PlanAsync("mmc", ["ROMS/PS/Game"], keepCopy: false, Ct);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Contains(
            "The handheld said no. Removed: mmc/ROMS/PS/Game/1.chd. Not removed: mmc/ROMS/PS/Game/2.chd, " +
            "mmc/ROMS/PS/Game/3.chd, mmc/ROMS/PS/Game. ", error.Message);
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
                (await Assert.ThrowsAsync<AnbernicException>(
                    () => writer.RemoveFilesAsync([target], _ => { }, new List<DevicePath>(), Ct))).Kind);
        Assert.Empty(_usb.Log);
    }
}
