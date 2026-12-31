using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Games;
using AnbernicMcp.Reading;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class InstallApplyTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-apply").FullName;
    private DashboardClient _client = null!;

    private sealed record Server(PendingChanges Changes, InstallPlanner Planner);

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
        await Card("/mnt/mmc/ROMS/PS/x.chd", "x");
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private Server ServerFor(DashboardClient client)
    {
        var layout = new CardLayout();
        var cards = new DashboardReaders(client);
        var backups = new BackupStore(Path.Combine(_pc, "backups"), TimeProvider.System);
        var changes = new PendingChanges(
            TimeProvider.System, new DashboardRoute(new DeviceWriter(client, backups)), cards);
        return new Server(changes, new InstallPlanner(cards, layout, Parts.Catalogues(client, layout, _pc),
            new BiosInspector(layout), new DeviceWriter(client, backups), changes));
    }

    private string Pc(string name, string text)
    {
        var path = Path.Combine(_pc, name);
        File.WriteAllText(path, text);
        return path;
    }

    private Task Card(string path, string text) => dashboard.WriteFileAsync(path, Encoding.UTF8.GetBytes(text));

    private async Task<string?> OnCard(string name) =>
        await dashboard.ReadFileAsync($"/mnt/mmc/ROMS/PS/{name}") is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private Task<Listing?> Staging() => _client.BrowseAsync(DevicePath.Of("mmc", "MUOS/anbernic-staging"), Ct);

    private Task<PlannedChange> Plan(Server server, bool overwrite = false, params string[] files) =>
        server.Planner.PlanAsync(new InstallRequest("PS1", "Crash", files, "mmc", null, overwrite, []), Ct);

    private Task<PlannedChange> PlanTwoDiscs(Server server) =>
        Plan(server, false, Pc("d1.chd", "first disc"), Pc("d2.chd", "second disc"));

    private static Task<string> Apply(Server server, PlannedChange change, IProgress<TransferProgress>? progress = null) =>
        server.Changes.ApplyAsync(change.Id, change.Summary, progress, Ct);

    private async Task<DashboardClient> Dropping(Func<HttpRequestMessage, bool> drop)
    {
        var client = new DashboardClient(dashboard.BaseUrl, new DroppingHandler(drop));
        await client.UnlockAsync(await dashboard.CurrentCodeAsync(), Ct);
        return client;
    }

    [Fact]
    public async Task A_linked_game_is_installed_whole()
    {
        Directory.CreateDirectory(Path.Combine(_pc, "library"));
        // Longer than the path the link holds, as a game is.
        var game = new string('g', 5000);
        var link = Path.Combine(_pc, "crash.chd");
        try
        {
            File.CreateSymbolicLink(link, Pc(Path.Combine("library", "real.chd"), game));
        }
        catch (Exception e) when (OperatingSystem.IsWindows() && e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Making a link needs extra rights on this Windows PC.");
        }

        var server = ServerFor(_client);

        var change = await Plan(server, false, link);
        await Apply(server, change);

        Assert.Equal(game, await OnCard("crash.chd"));
    }

    [Fact]
    public async Task Two_disc_game_arrives_whole()
    {
        var server = ServerFor(_client);

        var result = await Apply(server, await PlanTwoDiscs(server));

        Assert.Equal("first disc", await OnCard("d1.chd"));
        Assert.Equal("second disc", await OnCard("d2.chd"));
        Assert.Equal("d1.chd\nd2.chd\n", await OnCard("Crash.m3u"));
        Assert.Contains("mmc/ROMS/PS/Crash.m3u", result);
        Assert.Null(await Staging());
    }

    [Fact]
    public async Task A_new_folder_and_a_bios_file_arrive()
    {
        await dashboard.ExecAsync("rm -r /mnt/mmc/ROMS/PS");
        await Card("/mnt/mmc/MUOS/info/manifest/core.json", """
            { "Sony PlayStation": { "friendly": ["ps1", "ps"], "bios": [ { "file": "sub/scph101.bin", "hash": "" } ] } }
            """);
        var server = ServerFor(_client);
        var change = await server.Planner.PlanAsync(new InstallRequest(
            "PS1", "Crash", [Pc("crash.chd", "game")], "mmc", "PS", false, [Pc("scph101.bin", "bios")]), Ct);

        await Apply(server, change);

        Assert.Equal("game", await OnCard("crash.chd"));
        Assert.Equal("bios"u8.ToArray(), await dashboard.ReadFileAsync("/mnt/mmc/MUOS/bios/sub/scph101.bin"));
    }

    [Fact]
    public async Task Replaced_file_is_copied_to_the_pc()
    {
        await Card("/mnt/mmc/ROMS/PS/crash.chd", "old");
        var server = ServerFor(_client);

        await Apply(server, await Plan(server, true, Pc("crash.chd", "newer")));

        Assert.Equal("newer", await OnCard("crash.chd"));
        var kept = Assert.Single(Directory.EnumerateFiles(Path.Combine(_pc, "backups"), "*", SearchOption.AllDirectories));
        Assert.EndsWith(Path.Combine("mmc", "ROMS", "PS", "crash.chd"), kept);
        Assert.Equal("old", await File.ReadAllTextAsync(kept, Ct));
    }

    [Fact]
    public async Task Drop_during_upload_changes_nothing()
    {
        var uploads = 0;
        using var flaky = await Dropping(request => request.Method == HttpMethod.Put && ++uploads == 2);
        var broken = ServerFor(flaky);
        var change = await PlanTwoDiscs(broken);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(broken, change));

        Assert.Equal(ErrorKind.Unreachable, error.Kind);
        Assert.Contains("Nothing on the handheld was changed", error.Message);
        Assert.Null(await OnCard("d1.chd"));
        Assert.Null(await OnCard("d2.chd"));
        Assert.Null(await OnCard("Crash.m3u"));
        Assert.Null(await Staging());

        var server = ServerFor(_client);
        await Apply(server, await PlanTwoDiscs(server));

        Assert.Equal("d1.chd\nd2.chd\n", await OnCard("Crash.m3u"));
        Assert.Null(await Staging());
    }

    [Fact]
    public async Task Drop_during_move_reports_what_moved()
    {
        var moves = 0;
        using var flaky = await Dropping(
            request => request.RequestUri!.AbsolutePath.Contains("/move/") && ++moves == 2);
        var broken = ServerFor(flaky);
        var change = await PlanTwoDiscs(broken);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(broken, change));

        Assert.Contains("Moved into place: mmc/ROMS/PS/d1.chd.", error.Message);
        Assert.Contains("Not moved: mmc/ROMS/PS/d2.chd, mmc/ROMS/PS/Crash.m3u.", error.Message);
        Assert.Equal("first disc", await OnCard("d1.chd"));
        Assert.Null(await OnCard("Crash.m3u"));

        var server = ServerFor(_client);
        var again = await PlanTwoDiscs(server);
        Assert.Contains(again.Details, line => line.StartsWith("skip mmc/ROMS/PS/d1.chd"));
        await Apply(server, again);

        Assert.Equal("d1.chd\nd2.chd\n", await OnCard("Crash.m3u"));
        Assert.Null(await Staging());
    }

    private sealed class Recorded : IProgress<TransferProgress>
    {
        public List<TransferProgress> Reports { get; } = [];

        public void Report(TransferProgress value) => Reports.Add(value);
    }

    [Fact]
    public async Task Progress_ends_at_the_total()
    {
        var server = ServerFor(_client);
        var progress = new Recorded();

        await Apply(server, await PlanTwoDiscs(server), progress);

        var total = "first disc".Length + "second disc".Length + "d1.chd\nd2.chd\n".Length;
        Assert.All(progress.Reports, report => Assert.Equal(total, report.Total));
        Assert.Equal(total, progress.Reports[^1].Done);
        Assert.Equal(progress.Reports.Select(report => report.Done).Distinct().Order(), progress.Reports.Select(report => report.Done));
    }

    [Fact]
    public async Task Leftovers_of_a_cut_off_copy_do_not_block_the_next_one()
    {
        await dashboard.ExecAsync(
            "mkdir -p /mnt/sdcard/ROMS/PS /mnt/sdcard/MUOS/anbernic-staging/old && " +
            "dd if=/dev/zero of=/mnt/sdcard/MUOS/anbernic-staging/old/0-disc bs=1M count=40");
        var server = ServerFor(_client);
        var game = Path.Combine(_pc, "game.chd");
        await using (var content = File.Create(game))
            content.SetLength(30 * 1024 * 1024); // more than is free until the leftovers are gone

        var change = await server.Planner.PlanAsync(
            new InstallRequest("PS1", "Game", [game], "sdcard", null, false, []), Ct);
        await Apply(server, change);

        Assert.Equal("31457280", (await dashboard.ExecAsync("stat -c %s /mnt/sdcard/ROMS/PS/game.chd")).Trim());
        Assert.Null(await _client.BrowseAsync(DevicePath.Of("sdcard", "MUOS/anbernic-staging"), Ct));
    }

    // What the writer and the reader need must last as long as the copy, not as long as the call.
    [Fact]
    public async Task An_install_goes_on_after_its_call_has_answered()
    {
        var server = ServerFor(_client);
        var change = await PlanTwoDiscs(server);
        var copies = new Copies(TimeProvider.System, TimeSpan.Zero);

        var said = await copies.RunAsync(change.Id,
            (progress, stop) => server.Changes.ApplyAsync(change.Id, change.Summary, progress, stop), null, Ct);
        Assert.StartsWith("Not finished", said);

        while (said.StartsWith("Not finished", StringComparison.Ordinal))
        {
            await Task.Delay(100, Ct);
            said = await copies.CheckAsync(change.Id, null, Ct);
        }

        Assert.StartsWith("Installed Crash", said);
        Assert.Equal("second disc", await OnCard("d2.chd"));
        Assert.Null(await Staging());
    }

    [Fact]
    public async Task Cancelling_once_files_are_moving_does_not_stop_half_way()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var client = new DashboardClient(dashboard.BaseUrl, new InterferingHandler(async request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/move/")) await cancel.CancelAsync();
        }));
        await client.UnlockAsync(await dashboard.CurrentCodeAsync(), Ct);
        var server = ServerFor(client);
        var change = await PlanTwoDiscs(server);

        await server.Changes.ApplyAsync(change.Id, change.Summary, null, cancel.Token);

        Assert.Equal("first disc", await OnCard("d1.chd"));
        Assert.Equal("second disc", await OnCard("d2.chd"));
        Assert.Equal("d1.chd\nd2.chd\n", await OnCard("Crash.m3u"));
        Assert.Null(await Staging());
    }

    [Fact]
    public async Task A_file_that_appears_during_the_upload_is_not_overwritten()
    {
        using var client = new DashboardClient(dashboard.BaseUrl, new InterferingHandler(async request =>
        {
            if (request.Method == HttpMethod.Put) await Card("/mnt/mmc/ROMS/PS/d1.chd", "someone else's");
        }));
        await client.UnlockAsync(await dashboard.CurrentCodeAsync(), Ct);
        var server = ServerFor(client);
        var change = await PlanTwoDiscs(server);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(server, change));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("Nothing on the handheld was changed", error.Message);
        Assert.Equal("someone else's", await OnCard("d1.chd"));
        Assert.Null(await OnCard("d2.chd"));
    }

    [Fact]
    public async Task An_install_goes_ahead_while_a_game_runs()
    {
        var server = ServerFor(_client);
        var change = await PlanTwoDiscs(server);
        await dashboard.SetRunningAsync("retroarch", "Crash");

        await Apply(server, change);

        Assert.Equal("first disc", await OnCard("d1.chd"));
    }
}
