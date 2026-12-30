using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Games;
using AnbernicMcp.Removal;

namespace AnbernicMcp.DashboardTests;

/// <summary>Writing over the cable with Wi-Fi off, going off, or seeing something else.</summary>
[Collection("dashboard")]
public class UsbOfflineWriteTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Change = "0123456789ab";
    private const string Ps = "/mnt/mmc/ROMS/PS";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-offline").FullName;
    private readonly ContainerUsb _usb = new(dashboard);
    // Gets no answer, as with Wi-Fi off.
    private readonly DashboardClient _silent = new(dashboard.BaseUrl, new DroppingHandler(_ => true));
    // Answers. Never unlocked: the dashboard is only read.
    private readonly DashboardClient _live = new(dashboard.BaseUrl);
    private BackupStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _store = new BackupStore(_pc, TimeProvider.System);
        await Card($"{Ps}/x.chd", "x");
    }

    public async ValueTask DisposeAsync()
    {
        _silent.Dispose();
        _live.Dispose();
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

    private async Task<UsbWriter> Writer(DashboardClient client) =>
        new((await _usb.OpenAsync(Ct))!, Parts.Wifi(client), client, _store);

    private static WriteItem Item(string path, string text)
    {
        var content = Encoding.UTF8.GetBytes(text);
        return new WriteItem(
            DevicePath.Of("mmc", path), content.Length, CopyStage.Data, () => new MemoryStream(content));
    }

    private static Task Copy(UsbWriter writer, IReadOnlyList<WriteItem> items, CancellationToken ct) =>
        writer.StagedAsync(Change, items, _ => Task.CompletedTask, null, ct);

    private string Replaced() => Assert.Single(Directory.GetDirectories(Path.Combine(_pc, "replaced")));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Copy_edit_and_removal_work(bool answers)
    {
        var client = answers ? _live : _silent;
        await Card($"{Ps}/a.chd", "old");
        await Card($"{Ps}/.anbernic-ffffffffffff-0.part", "left by a stopped copy, and listed");

        await using var copy = await Writer(client);
        await Copy(copy, [Item("ROMS/PS/a.chd", "new"), Item("ROMS/PS/New/b.chd", "bbbb")], Ct);
        await using var edit = await Writer(client);
        await edit.ReplaceAsync(DevicePath.Of("mmc", "ROMS/PS/x.chd"), "xx"u8.ToArray(), Ct);
        await using var removal = await Writer(client);
        await removal.RemoveFilesAsync(
            [DevicePath.Of("mmc", "ROMS/PS/New/b.chd")], _ => { }, new List<DevicePath>(), Ct);
        var gone = await removal.RemoveEmptyFolderAsync(DevicePath.Of("mmc", "ROMS/PS/New"), Ct);

        Assert.True(gone);
        Assert.Equal("a.chd\nx.chd", await Names(Ps));
        Assert.Equal("new", await OnCard($"{Ps}/a.chd"));
        Assert.Equal("xx", await OnCard($"{Ps}/x.chd"));
        Assert.Equal(
            (!answers, !answers, !answers), (copy.WifiMissed, edit.WifiMissed, removal.WifiMissed));
    }

    // Windows knows what it sent, so only the handheld can say what arrived.
    [Fact]
    public async Task A_copy_that_arrives_short_is_noticed_with_no_answer()
    {
        _usb.Sent = bytes => bytes.Length > 1 ? bytes[..^1] : bytes;
        await using var writer = await Writer(_silent);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => Copy(writer, [Item("ROMS/PS/a.chd", "new")], Ct));

        Assert.Contains("did not arrive whole", error.Message);
        Assert.Equal("x.chd", await Names(Ps));
        Assert.Equal("", await PartFiles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_stopped_send_is_cleared_with_no_answer(bool cancelled)
    {
        await Card($"{Ps}/a.chd", "old");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sends = 0;
        _usb.Before = (operation, _) =>
        {
            // The second send only: the one byte sent to reclaim a half file is let through.
            if (operation != "send" || ++sends != 2) return;
            if (cancelled) cancel.Cancel();
            else throw new AnbernicException(ErrorKind.Unavailable, "The cable came out.");
        };
        await using var writer = await Writer(_silent);

        var error = await Record.ExceptionAsync(() =>
            Copy(writer, [Item("ROMS/PS/a.chd", "newer"), Item("ROMS/PS/New/b.chd", "bbbb")], cancel.Token));

        if (cancelled) Assert.IsAssignableFrom<OperationCanceledException>(error);
        else Assert.Contains("The cable came out.", error!.Message);
        Assert.Equal("", await PartFiles());
        Assert.Equal("old", await OnCard($"{Ps}/a.chd"));
        Assert.Equal("a.chd\nx.chd", await Names(Ps));
    }

    [Fact]
    public async Task Wi_Fi_dropping_during_a_removal_misreports_nothing()
    {
        await Card($"{Ps}/Game.m3u", "Game/d.chd\n");
        await Card($"{Ps}/Game/d.chd", "disc");
        var dropped = false;
        using var client = new DashboardClient(dashboard.BaseUrl, new DroppingHandler(_ => dropped));
        _usb.Before = (operation, _) => dropped |= operation == "delete";
        var cards = new ThroughCable(_usb, client);
        var changes = new PendingChanges(TimeProvider.System, new CableRoute(_usb, client, _store), cards);
        var plan = await new RemovalPlanner(cards, Parts.Menus(client), _store, changes)
            .PlanAsync("mmc", ["ROMS/PS/Game.m3u", "ROMS/PS/Game"], keepCopy: false, Ct);

        var result = await changes.ApplyAsync(plan.Id, plan.Summary, null, Ct);

        Assert.StartsWith("Removed 2 files (", result);
        Assert.DoesNotContain("in place", result, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(
            "Done over the USB cable. Wi-Fi did not answer, so it was not checked that the files are as the cable " +
            "showed them.", result);
        Assert.Equal("x.chd", await Names(Ps));
    }

    [Fact]
    public async Task A_folder_the_cable_lists_as_not_empty_is_kept()
    {
        await Card($"{Ps}/Game/d.chd", "disc");
        await using var writer = await Writer(_silent);

        var gone = await writer.RemoveEmptyFolderAsync(DevicePath.Of("mmc", "ROMS/PS/Game"), Ct);

        Assert.False(gone);
        Assert.Equal("disc", await OnCard($"{Ps}/Game/d.chd"));
        Assert.Empty(_usb.Log);
    }

    [Fact]
    public async Task Wi_Fi_seeing_more_than_the_cable_keeps_the_folder()
    {
        await Card($"{Ps}/Game/.anbernic-ffffffffffff-0.part", "cut");
        _usb.Lose(DevicePath.Of("mmc", "ROMS/PS/Game/.anbernic-ffffffffffff-0.part"));
        await using var writer = await Writer(_live);

        var gone = await writer.RemoveEmptyFolderAsync(DevicePath.Of("mmc", "ROMS/PS/Game"), Ct);

        Assert.False(gone);
        Assert.Equal("cut", await OnCard($"{Ps}/Game/.anbernic-ffffffffffff-0.part"));
        Assert.Empty(_usb.Log);
    }

    [Fact]
    public async Task A_file_only_Wi_Fi_sees_is_not_written_over()
    {
        await Card($"{Ps}/a.chd", "old");
        _usb.Lose(DevicePath.Of("mmc", "ROMS/PS/a.chd"));
        await using var writer = await Writer(_live);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => Copy(writer, [Item("ROMS/PS/a.chd", "new")], Ct));

        Assert.Contains("mmc/ROMS/PS/a.chd is already on the handheld.", error.Message);
        Assert.Equal("old", await OnCard($"{Ps}/a.chd"));
    }

    [Fact]
    public async Task A_folder_still_there_after_its_removal_is_not_reported_removed()
    {
        await dashboard.ExecAsync($"mkdir '{Ps}/Empty'");
        _usb.Lose(DevicePath.Of("mmc", "ROMS/PS/Empty"));
        await using var writer = await Writer(_live);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => writer.RemoveEmptyFolderAsync(DevicePath.Of("mmc", "ROMS/PS/Empty"), Ct));

        Assert.Contains("mmc/ROMS/PS/Empty is still on the handheld", error.Message);
    }

    [Fact]
    public async Task A_folder_on_a_card_that_is_out_is_not_reported_removed()
    {
        _usb.SecondCard = false;
        await using var writer = await Writer(_silent);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => writer.RemoveEmptyFolderAsync(DevicePath.Of("sdcard", "ROMS/PS/Game"), Ct));

        Assert.Equal(ErrorKind.NotFound, error.Kind);
        Assert.Equal("The storage sdcard is not available on the handheld.", error.Message);
    }

    // The cable says all is well and is wrong.
    [Theory]
    [InlineData("size", "did not arrive whole over USB.")]
    [InlineData("contents", "did not arrive over USB as it was sent.")]
    public async Task What_Wi_Fi_sees_counts_against_the_cable(string wrong, string said)
    {
        await Card($"{Ps}/a.chd", "old");
        if (wrong == "size")
        {
            _usb.Sent = bytes => bytes.Length > 1 ? bytes[..^1] : bytes;
            _usb.Listed = (_, entries) =>
                [.. entries.Select(e => PartFile.Is(e.Name) ? e with { Bytes = e.Bytes + 1 } : e)];
        }
        else
        {
            static byte[] Turned(byte[] bytes) =>
                bytes.Length > 1 ? [(byte)(bytes[0] ^ 1), .. bytes[1..]] : bytes;
            _usb.Sent = Turned;
            _usb.Received = Turned;
        }

        await using var writer = await Writer(_live);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => wrong == "size"
            ? Copy(writer, [Item("ROMS/PS/a.chd", "newer")], Ct)
            : writer.ReplaceAsync(DevicePath.Of("mmc", "ROMS/PS/a.chd"), "newer"u8.ToArray(), Ct));

        Assert.StartsWith("Nothing on the handheld was changed.", error.Message);
        Assert.Contains(said, error.Message);
        Assert.Equal("old", await OnCard($"{Ps}/a.chd"));
        Assert.Equal("", await PartFiles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_pulled_cable_during_a_copy_claims_nothing_that_is_not_known(bool answers)
    {
        await Card($"{Ps}/a.chd", "old");
        PullAtRenameOf("a.chd");
        await using var writer = await Writer(answers ? _live : _silent);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => Copy(writer, [Item("ROMS/PS/a.chd", "new")], Ct));

        var lost = answers
            ? ""
            : "It could not be told whether mmc/ROMS/PS/a.chd was moved: if it is not there, it is on the card as " +
              $".anbernic-{Change}-0-a.chd.old. A copy of it is on this PC in {Replaced()}. ";
        Assert.Equal(
            "The copy stopped part way through. The cable came out. In place: nothing. " +
            $"Not in place: mmc/ROMS/PS/a.chd. {lost}Plan it again; files that arrived are skipped.",
            error.Message);
        Assert.Equal("old", await OnCard($"{Ps}/a.chd"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_pulled_cable_during_an_edit_claims_nothing_that_is_not_known(bool answers)
    {
        PullAtRenameOf("x.chd");
        await using var writer = await Writer(answers ? _live : _silent);

        var error = await Assert.ThrowsAsync<AnbernicException>(
            () => writer.ReplaceAsync(DevicePath.Of("mmc", "ROMS/PS/x.chd"), "xx"u8.ToArray(), Ct));

        var part = await PartFiles();
        var id = part[(part.LastIndexOf('/') + 1)..^".part".Length];
        Assert.StartsWith(
            answers
                ? "Nothing on the handheld was changed. The cable came out."
                : "The edit stopped part way. The cable came out. It could not be told whether mmc/ROMS/PS/x.chd " +
                  $"was moved: if it is not there, it is on the card as {id}-x.chd.old. A copy of the old file is " +
                  $"on this PC in {Replaced()}.",
            error.Message);
        Assert.Equal("x", await OnCard($"{Ps}/x.chd"));
    }

    // From the rename on, nothing gets through.
    private void PullAtRenameOf(string name)
    {
        var pulled = false;
        _usb.Before = (operation, path) =>
        {
            pulled |= operation == "rename" && path.Name == name;
            if (pulled) throw new AnbernicException(ErrorKind.Unavailable, "The cable came out.");
        };
    }
}
