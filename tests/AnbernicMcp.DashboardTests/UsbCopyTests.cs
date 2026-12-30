using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Games;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class UsbCopyTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Change = "0123456789ab";
    private const string Ps = "/mnt/mmc/ROMS/PS";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Seen : IProgress<TransferProgress>
    {
        public List<string> Messages { get; } = [];

        public void Report(TransferProgress value) => Messages.Add(value.Message);
    }

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-usb").FullName;
    private readonly ContainerUsb _usb = new(dashboard);
    // Never unlocked: the dashboard is only read.
    private readonly DashboardClient _client = new(dashboard.BaseUrl);

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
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

    private static WriteItem Item(string path, string text, CopyStage stage = CopyStage.Data, string root = "mmc")
    {
        var content = Encoding.UTF8.GetBytes(text);
        return new WriteItem(DevicePath.Of(root, path), content.Length, stage, () => new MemoryStream(content));
    }

    private async Task Copy(
        IReadOnlyList<WriteItem> items, Func<CancellationToken, Task>? beforeMoving = null,
        IProgress<TransferProgress>? progress = null, CancellationToken? ct = null)
    {
        var store = new BackupStore(_pc, TimeProvider.System);
        await using var writer = new UsbWriter((await _usb.OpenAsync(Ct))!, Parts.Wifi(_client), _client, store);
        await writer.StagedAsync(Change, items, beforeMoving ?? (_ => Task.CompletedTask), progress, ct ?? Ct);
    }

    private string Kept(params string[] path) =>
        Path.Combine([Assert.Single(Directory.GetDirectories(Path.Combine(_pc, "replaced"))), .. path]);

    [Fact]
    public async Task A_game_is_copied_without_the_code()
    {
        await Copy(
        [
            Item("ROMS/PS/Crash/Crash.m3u", "d1.chd\n", CopyStage.Playlist),
            Item("ROMS/PS/Crash/d1.chd", "first disc"),
        ]);

        Assert.Equal("first disc", await OnCard($"{Ps}/Crash/d1.chd"));
        Assert.Equal("d1.chd\n", await OnCard($"{Ps}/Crash/Crash.m3u"));
        Assert.Equal("", await PartFiles());
        var named = _usb.Log.Where(line => line.StartsWith("rename ")).Select(line => line.Split(' ')[^1]);
        Assert.Equal(["d1.chd", "Crash.m3u"], named);
    }

    [Fact]
    public async Task A_replaced_file_is_on_the_PC_first()
    {
        await Card($"{Ps}/a.chd", "old");
        var kept = false;
        _usb.Before = (operation, path) =>
        {
            if (operation == "rename" && path.Name == "a.chd") kept = File.Exists(Kept("mmc", "ROMS", "PS", "a.chd"));
        };

        await Copy([Item("ROMS/PS/a.chd", "new")]);

        Assert.True(kept);
        Assert.Equal("new", await OnCard($"{Ps}/a.chd"));
        Assert.Equal("old", await File.ReadAllTextAsync(Kept("mmc", "ROMS", "PS", "a.chd"), Ct));
    }

    [Fact]
    public async Task A_name_in_other_case_is_replaced_not_doubled()
    {
        await Card($"{Ps}/A.CHD", "old");

        await Copy([Item("ROMS/PS/a.chd", "new")]);

        Assert.Equal("a.chd\nx.chd", await Names(Ps));
        Assert.Equal("new", await OnCard($"{Ps}/a.chd"));
    }

    [Fact]
    public async Task A_long_non_English_name_arrives()
    {
        var foreign = "Pokémon – ポケ (Disc 1) [v1.1].chd";
        var lengthy = new string('n', 196) + ".chd";

        await Copy([Item($"ROMS/PS/{foreign}", "one"), Item($"ROMS/PS/{lengthy}", "two")]);

        Assert.Equal("one", await OnCard($"{Ps}/{foreign}"));
        Assert.Equal("two", await OnCard($"{Ps}/{lengthy}"));
    }

    [Theory]
    [InlineData("the second send fails")]
    [InlineData("a byte is lost on the way")]
    [InlineData("a last check fails")]
    public async Task A_failure_before_naming_changes_nothing(string failure)
    {
        await Card($"{Ps}/a.chd", "old");
        var sends = 0;
        if (failure == "the second send fails")
            _usb.Before = (operation, path) =>
            {
                // The one byte sent to reclaim a half file is let through.
                if (operation == "send" && ++sends == 2)
                    throw new AnbernicException(ErrorKind.Unavailable, "The cable came out.");
            };
        if (failure == "a byte is lost on the way") _usb.Sent = bytes => bytes.Length > 1 ? bytes[..^1] : bytes;
        Func<CancellationToken, Task>? last = failure == "a last check fails"
            ? _ => throw new AnbernicException(ErrorKind.Refused, "A game is running.")
            : null;

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => Copy([Item("ROMS/PS/a.chd", "newer"), Item("ROMS/PS/New/b.chd", "bbbb")], last));

        Assert.StartsWith("Nothing on the handheld was changed.", error.Message);
        Assert.Equal("old", await OnCard($"{Ps}/a.chd"));
        Assert.Equal("", await PartFiles());
        Assert.Equal("a.chd\nx.chd", await Names(Ps));
    }

    [Fact]
    public async Task Cancelling_while_sending_cleans_up()
    {
        await Card($"{Ps}/a.chd", "old");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sends = 0;
        _usb.Before = (operation, _) =>
        {
            if (operation == "send" && ++sends == 2) cancel.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Copy(
            [Item("ROMS/PS/a.chd", "newer"), Item("ROMS/PS/New/b.chd", "bbbb")], ct: cancel.Token));

        Assert.Equal("old", await OnCard($"{Ps}/a.chd"));
        Assert.Equal("", await PartFiles());
        Assert.Equal("a.chd\nx.chd", await Names(Ps));
    }

    [Fact]
    public async Task A_file_that_cannot_be_named_leaves_the_old_one_in_its_place()
    {
        await Card($"{Ps}/a.chd", "old");
        _usb.Before = (operation, path) =>
        {
            if (operation == "rename" && path.Name.EndsWith(".part"))
                throw new AnbernicException(ErrorKind.Unavailable, "The handheld said no.");
        };

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Copy([Item("ROMS/PS/a.chd", "new")]));

        Assert.Equal(
            "The copy stopped part way through. The handheld said no. In place: nothing. " +
            "Not in place: mmc/ROMS/PS/a.chd. Plan it again; files that arrived are skipped.",
            error.Message);
        Assert.Equal("old", await OnCard($"{Ps}/a.chd"));
        Assert.Equal("new", await OnCard($"{Ps}/.anbernic-{Change}-0.part"));
        Assert.Equal("old", await File.ReadAllTextAsync(Kept("mmc", "ROMS", "PS", "a.chd"), Ct));
    }

    [Fact]
    public async Task A_folder_is_not_moved_aside_for_a_file()
    {
        await Card($"{Ps}/Game/d.chd", "disc");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Copy([Item("ROMS/PS/Game", "new")]));

        Assert.StartsWith("Nothing on the handheld was changed. mmc/ROMS/PS/Game is a folder.", error.Message);
        Assert.Equal("disc", await OnCard($"{Ps}/Game/d.chd"));
        Assert.Equal("", await PartFiles());
    }

    [Fact]
    public async Task A_file_that_appears_before_naming_is_not_written_over()
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Copy(
            [Item("ROMS/PS/a.chd", "new")], _ => Card($"{Ps}/a.chd", "appeared")));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("mmc/ROMS/PS/a.chd is already on the handheld.", error.Message);
        Assert.Equal("appeared", await OnCard($"{Ps}/a.chd"));
    }

    [Fact]
    public async Task Leftovers_are_removed_first()
    {
        await Card($"{Ps}/.anbernic-ffffffffffff-0.part", "cut");
        await Card($"{Ps}/.anbernic-ffffffffffff-1.part", "cut and out of sight");
        _usb.Lose(DevicePath.Of("mmc", "ROMS/PS/.anbernic-ffffffffffff-1.part"));
        await Card("/mnt/mmc/MUOS/anbernic-staging/ffffffffffff/0-x.chd", "cut");

        await Copy([Item("ROMS/PS/a.chd", "new")]);

        Assert.Equal("", await PartFiles());
        Assert.Null(await OnCard("/mnt/mmc/MUOS/anbernic-staging/ffffffffffff/0-x.chd"));
        Assert.Equal("new", await OnCard($"{Ps}/a.chd"));
    }

    // It may be the only whole copy of its file on the card.
    [Fact]
    public async Task A_file_set_aside_earlier_is_left_alone()
    {
        await Card($"{Ps}/.anbernic-ffffffffffff-0-a.chd.old", "the only copy");

        await Copy([Item("ROMS/PS/a.chd", "new")]);

        Assert.Equal("the only copy", await OnCard($"{Ps}/.anbernic-ffffffffffff-0-a.chd.old"));
    }

    [Theory]
    [InlineData("system", "share/info/config/a.cfg")]
    [InlineData("usb", "a.txt")]
    public async Task A_path_off_the_cards_is_refused(string root, string path)
    {
        var error = await Assert.ThrowsAsync<AnbernicException>(() => Copy([Item(path, "x", root: root)]));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Empty(_usb.Log);
    }

    [Fact]
    public async Task Progress_says_not_to_unplug()
    {
        var seen = new Seen();

        await Copy([Item("ROMS/PS/a.chd", "new")], progress: seen);

        Assert.Contains("Copying a.chd over USB, do not unplug (1 of 1)", seen.Messages);
    }
}
