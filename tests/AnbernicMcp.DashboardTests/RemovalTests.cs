using System.Text;
using AnbernicMcp.Changes;
using AnbernicMcp.Dashboard;
using AnbernicMcp.Device;
using AnbernicMcp.Reading;
using AnbernicMcp.Removal;

namespace AnbernicMcp.DashboardTests;

[Collection("dashboard")]
public class RemovalTests(DashboardFixture dashboard) : IAsyncLifetime
{
    private const string Game = "ROMS/PS/Game";
    private const string Playlist = Game + "/Game.m3u";
    private const string Disc1 = Game + "/.hidden/Disc 1.chd";
    private const string Disc2 = Game + "/.hidden/Disc 2.chd";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _pc = Directory.CreateTempSubdirectory("anbernic-removal").FullName;
    private DashboardClient _client = null!;
    private PendingChanges _changes = null!;
    private RemovalPlanner _planner = null!;

    public async ValueTask InitializeAsync()
    {
        await dashboard.ResetCardsAsync();
        _client = await dashboard.UnlockedClientAsync();
        (_planner, _changes) = Build(_client);

        await Card(Playlist, "12345");
        await Card(Disc1, "disc1");
        await Card(Disc2, "disc2");
    }

    public async ValueTask DisposeAsync()
    {
        await dashboard.ResetCardsAsync();
        Directory.Delete(_pc, recursive: true);
    }

    private (RemovalPlanner, PendingChanges) Build(
        DashboardClient client, Func<long?>? freeBytes = null, TimeSpan? renewEvery = null)
    {
        var store = new BackupStore(_pc, TimeProvider.System, freeBytes);
        var cards = new DashboardReaders(client);
        var changes = new PendingChanges(
            TimeProvider.System, new DashboardRoute(new DeviceWriter(client, store)), cards);
        return (new RemovalPlanner(cards, Parts.Menus(client), store, changes, renewEvery), changes);
    }

    private Task Card(string path, string text) =>
        dashboard.WriteFileAsync("/mnt/mmc/" + path, Encoding.UTF8.GetBytes(text));

    private async Task<string?> OnCard(string path) =>
        await dashboard.ReadFileAsync("/mnt/mmc/" + path) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    private Task<PlannedChange> Plan(params string[] paths) => _planner.PlanAsync("mmc", paths, keepCopy: true, Ct);

    private Task<PlannedChange> PlanWithoutCopy(params string[] paths) =>
        _planner.PlanAsync("mmc", paths, keepCopy: false, Ct);

    private Task<string> Apply(PlannedChange change) => _changes.ApplyAsync(change.Id, change.Summary, null, Ct);

    private static async Task<ErrorKind> Failure(Func<Task> work) =>
        (await Assert.ThrowsAsync<AnbernicException>(work)).Kind;

    [Fact]
    public async Task Lists_hidden_files_and_says_a_copy_is_kept()
    {
        var change = await Plan(Game);

        Assert.Equal("Remove 3 files (15 B) from mmc, keeping a copy on this PC: ROMS/PS/Game", change.Summary);
        Assert.Contains("folder mmc/ROMS/PS/Game (removed once empty)", change.Details);
        Assert.Contains("remove mmc/ROMS/PS/Game/.hidden/Disc 1.chd (5 B)", change.Details);
        Assert.Equal($"copies go under {Path.Combine(_pc, "removed")}", change.Details[^2]);
        Assert.Equal("12345", await OnCard(Playlist));
    }

    [Fact]
    public async Task No_copy_is_said_before_any_name()
    {
        var name = "ROMS/PS/" + new string('x', 240);
        await Card(name, "12345");

        var change = await PlanWithoutCopy(name);

        Assert.StartsWith("Remove 1 file (5 B) from mmc, NO COPY KEPT: ", change.Summary);
        Assert.True(change.Summary.Length <= 200);
        Assert.Equal("No copy is kept. This cannot be undone.", change.Details[^2]);
    }

    [Theory]
    [InlineData("ROMS")]
    [InlineData("roms")]
    [InlineData("muos")]
    [InlineData("MUOS/save")]
    [InlineData("Muos/BIOS")]
    [InlineData("ROMS/PS/Game/.hidden")]
    [InlineData("")]
    public async Task Is_refused(string path)
    {
        await dashboard.ExecAsync("mkdir -p /mnt/mmc/MUOS/save /mnt/mmc/MUOS/bios");

        Assert.Equal(ErrorKind.Refused, await Failure(() => Plan(path)));
    }

    [Theory]
    [InlineData("system")]
    [InlineData("boot")]
    public async Task Only_cards(string root) =>
        Assert.Equal(ErrorKind.Refused, await Failure(() => _planner.PlanAsync(root, ["a"], true, Ct)));

    [Fact]
    public async Task A_missing_path_stops_the_plan() =>
        Assert.Equal(ErrorKind.NotFound, await Failure(() => Plan(Game, "ROMS/PS/Nope")));

    [Fact]
    public async Task Naming_nothing_is_said() => Assert.Equal(ErrorKind.Invalid, await Failure(() => Plan()));

    [Fact]
    public async Task A_folder_may_end_with_a_slash_and_nothing_counts_twice()
    {
        var change = await Plan("roms/ps/game/", Game, Playlist);

        Assert.StartsWith("Remove 3 files (15 B) ", change.Summary);
        Assert.Equal(3, change.Details.Count(line => line.StartsWith("remove ")));
        Assert.Single(change.Details, line => line.StartsWith("folder "));
    }

    [Fact]
    public async Task An_exact_name_wins_over_one_that_differs_only_in_case()
    {
        await Card("ROMS/PS/a.bin", "1");
        await Card("ROMS/PS/A.bin", "22");

        var change = await Plan("ROMS/PS/A.bin");

        Assert.Contains("remove mmc/ROMS/PS/A.bin (2 B)", change.Details);
    }

    [Fact]
    public async Task A_link_is_listed_and_never_followed()
    {
        await Card("ROMS/Other/keep.bin", "keep");
        await dashboard.ExecAsync($"ln -s /mnt/mmc/ROMS/Other /mnt/mmc/{Game}/link");

        var change = await Plan(Game);

        Assert.Contains("remove mmc/ROMS/PS/Game/link (a link; not copied)", change.Details);
        Assert.DoesNotContain(change.Details, line => line.Contains("keep.bin"));
        Assert.Equal(ErrorKind.Refused, await Failure(() => Plan(Game + "/link/keep.bin")));
    }

    [Fact]
    public async Task Past_500_files_the_rest_are_totalled()
    {
        await dashboard.ExecAsync(
            "mkdir -p /mnt/mmc/ROMS/PS/Big && cd /mnt/mmc/ROMS/PS/Big && for i in $(seq 1 600); do echo x > $i.bin; done");

        var change = await Plan("ROMS/PS/Big");

        Assert.Equal(500, change.Details.Count(line => line.StartsWith("remove ")));
        Assert.Contains("and 100 more files (200 B) in mmc/ROMS/PS/Big", change.Details);
    }

    [Fact]
    public async Task No_room_on_the_PC_stops_a_plan_that_copies()
    {
        var (planner, _) = Build(_client, freeBytes: () => 1);

        Assert.Equal(ErrorKind.NoSpace, await Failure(() => planner.PlanAsync("mmc", [Game], true, Ct)));
        await planner.PlanAsync("mmc", [Game], false, Ct);
    }

    [Theory]
    [InlineData("echo new > '/mnt/mmc/ROMS/PS/Game/new.sav'")]
    [InlineData("rm '/mnt/mmc/ROMS/PS/Game/Game.m3u'")]
    [InlineData("echo longer > '/mnt/mmc/ROMS/PS/Game/Game.m3u'")]
    [InlineData("rm -r '/mnt/mmc/ROMS/PS/Game'")]
    public async Task A_change_on_the_card_since_the_plan_is_noticed(string meanwhile)
    {
        var change = await Plan(Game);
        await dashboard.ExecAsync(meanwhile);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Equal(ErrorKind.Refused, error.Kind);
        Assert.Contains("has changed since the removal was planned", error.Message);
    }

    [Fact]
    public async Task Not_applied_while_a_game_runs()
    {
        var change = await Plan(Game);
        await dashboard.SetRunningAsync("retroarch", "Crash");

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Contains("Crash", error.Message);
        Assert.Equal("12345", await OnCard(Playlist));
    }

    private sealed class Reports(List<TransferProgress> seen) : IProgress<TransferProgress>
    {
        public void Report(TransferProgress value) => seen.Add(value);
    }

    private static bool IsDownload(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.Contains("/download/");

    private static bool IsDelete(HttpRequestMessage request) => request.Method == HttpMethod.Delete;

    private static bool IsStatus(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.EndsWith("/status.json");

    private string[] CopyFolders()
    {
        var removed = Path.Combine(_pc, "removed");
        return Directory.Exists(removed) ? Directory.GetDirectories(removed) : [];
    }

    /// <summary>Something that happens once, at the first status check after copying has begun.</summary>
    private static InterferingHandler AfterCopying(Func<Task> happens)
    {
        var copying = false;
        var happened = false;
        return new InterferingHandler(async request =>
        {
            copying |= IsDownload(request);
            if (!copying || happened || !IsStatus(request)) return;
            happened = true;
            await happens();
        });
    }

    /// <summary>A planner whose connection meets something on the way.</summary>
    private sealed record Connected(DashboardClient Client, RemovalPlanner Planner, PendingChanges Changes) : IDisposable
    {
        public void Dispose() => Client.Dispose();

        public Task<string> Apply(PlannedChange change, CancellationToken ct) =>
            Changes.ApplyAsync(change.Id, change.Summary, null, ct);
    }

    private async Task<Connected> ConnectAsync(DelegatingHandler handler, TimeSpan? renewEvery = null)
    {
        var client = new DashboardClient(dashboard.BaseUrl, handler);
        await client.UnlockAsync(await dashboard.CurrentCodeAsync(), Ct);
        var (planner, changes) = Build(client, renewEvery: renewEvery);
        return new Connected(client, planner, changes);
    }

    /// <summary>Something that happens once, as the first matching request goes out.</summary>
    private static InterferingHandler Meanwhile(Func<HttpRequestMessage, bool> when, Func<Task> happens)
    {
        var happened = false;
        return new InterferingHandler(async request =>
        {
            if (happened || !when(request)) return;
            happened = true;
            await happens();
        });
    }

    /// <summary>Applies a removal of the game over such a connection.</summary>
    private async Task<string> RemoveGame(DelegatingHandler handler, CancellationToken? ct = null)
    {
        using var connected = await ConnectAsync(handler);
        var change = await connected.Planner.PlanAsync("mmc", [Game], true, Ct);
        return await connected.Apply(change, ct ?? Ct);
    }

    private async Task AssertAllThere()
    {
        Assert.Equal("12345", await OnCard(Playlist));
        Assert.Equal("disc1", await OnCard(Disc1));
        Assert.Equal("disc2", await OnCard(Disc2));
    }

    private Task<Listing?> Browse(string folder) => _client.BrowseAsync(DevicePath.Of("mmc", folder), Ct);

    [Fact]
    public async Task Copies_everything_then_removes_it()
    {
        var seen = new List<TransferProgress>();
        var change = await Plan(Game);

        var result = await _changes.ApplyAsync(change.Id, change.Summary, new Reports(seen), Ct);

        Assert.Null(await Browse(Game));
        Assert.NotNull(await Browse("ROMS/PS"));
        var copies = Assert.Single(Directory.GetDirectories(Path.Combine(_pc, "removed")));
        var disc = Path.Combine(copies, "mmc", "ROMS", "PS", "Game", ".hidden", "Disc 1.chd");
        Assert.Equal("disc1", await File.ReadAllTextAsync(disc, Ct));
        Assert.Equal($"Removed 3 files (15 B) from mmc. Copies are in {copies}. Done over Wi-Fi.", result);
        // 15 bytes copied, then 3 files removed.
        Assert.Equal((18L, 18L), (seen[^1].Done, seen[^1].Total));
    }

    [Fact]
    public async Task Without_a_copy_nothing_is_written_to_the_PC()
    {
        var result = await Apply(await PlanWithoutCopy(Game));

        Assert.Null(await Browse(Game));
        Assert.False(Directory.Exists(Path.Combine(_pc, "removed")));
        Assert.Equal("Removed 3 files (15 B) from mmc. No copy was kept. Done over Wi-Fi.", result);
    }

    [Fact]
    public async Task The_removal_itself_reports_progress()
    {
        var seen = new List<TransferProgress>();
        var change = await PlanWithoutCopy(Game);

        await _changes.ApplyAsync(change.Id, change.Summary, new Reports(seen), Ct);

        Assert.Equal((3L, 3L), (seen[^1].Done, seen[^1].Total));
        Assert.Matches(@"^Removing .+ \(3 of 3\)$", seen[^1].Message);
    }

    [Fact]
    public async Task The_playlist_goes_first()
    {
        await Card(Game + "/a.chd", "a");
        await Card(Game + "/z.cue", "z");
        var deleted = new List<string>();

        await RemoveGame(new InterferingHandler(request =>
        {
            if (IsDelete(request)) deleted.Add(request.RequestUri!.AbsolutePath);
            return Task.CompletedTask;
        }));

        Assert.EndsWith("Game.m3u", deleted[0]);
        Assert.EndsWith("z.cue", deleted[1]);
    }

    [Fact]
    public async Task A_file_added_after_the_plan_stops_the_removal()
    {
        var change = await Plan(Game);
        await Card(Game + "/new.sav", "new");

        Assert.Equal(ErrorKind.Refused, await Failure(() => Apply(change)));
        await AssertAllThere();
    }

    [Fact]
    public async Task A_file_written_while_copying_stops_the_removal()
    {
        var handler = Meanwhile(IsDownload, () => Card(Game + "/new.sav", "new"));

        var error = await Assert.ThrowsAsync<AnbernicException>(() => RemoveGame(handler));

        Assert.Contains("Nothing on the handheld was changed", error.Message);
        Assert.Contains($"The copies made for it are in {Assert.Single(CopyFolders())}.", error.Message);
        await AssertAllThere();
    }

    [Fact]
    public async Task A_file_written_while_deleting_is_left()
    {
        var handler = Meanwhile(IsDelete, () => Card(Game + "/new.sav", "new"));

        var result = await RemoveGame(handler);

        Assert.Contains("Folders left in place, because something is still in them: mmc/ROMS/PS/Game.", result);
        Assert.Equal("new", await OnCard(Game + "/new.sav"));
        Assert.Null(await OnCard(Playlist));
    }

    [Fact]
    public async Task A_game_started_while_copying_stops_the_removal()
    {
        var handler = Meanwhile(IsDownload, async () =>
        {
            await dashboard.SetRunningAsync("retroarch", "Crash");
            await Task.Delay(TimeSpan.FromSeconds(2.5), Ct);
        });

        var error = await Assert.ThrowsAsync<AnbernicException>(() => RemoveGame(handler));

        Assert.Contains("Crash", error.Message);
        Assert.Contains("Nothing on the handheld was changed", error.Message);
        await AssertAllThere();
    }

    [Fact]
    public async Task A_copy_of_the_wrong_size_removes_nothing()
    {
        var handler = Meanwhile(IsDownload, () => Card(Disc1, "disc1 and more"));

        var error = await Assert.ThrowsAsync<AnbernicException>(() => RemoveGame(handler));

        Assert.Contains("wrong size", error.Message);
        Assert.Contains("Nothing on the handheld was changed", error.Message);
        Assert.Equal("disc1 and more", await OnCard(Disc1));
        Assert.Equal("12345", await OnCard(Playlist));
    }

    [Fact]
    public async Task A_dropped_connection_while_copying_removes_nothing()
    {
        var handler = new DroppingHandler(request =>
            IsDownload(request) && request.RequestUri!.AbsolutePath.Contains("Disc%202"));

        var error = await Assert.ThrowsAsync<AnbernicException>(() => RemoveGame(handler));

        Assert.Equal(ErrorKind.Unreachable, error.Kind);
        Assert.Contains("Nothing on the handheld was changed", error.Message);
        await AssertAllThere();
        Assert.Empty(CopyFolders());
    }

    [Fact]
    public async Task A_dropped_connection_while_deleting_is_reported_and_a_new_plan_finishes()
    {
        var deletes = 0;
        var handler = new DroppingHandler(request => IsDelete(request) && ++deletes == 2);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => RemoveGame(handler));

        Assert.Contains("stopped part way through", error.Message);
        Assert.Contains("Removed: mmc/ROMS/PS/Game/Game.m3u.", error.Message);
        Assert.Contains("Not removed: mmc/ROMS/PS/Game/.hidden/Disc 1.chd", error.Message);
        Assert.Contains("Copies of all the files are in", error.Message);
        Assert.Null(await OnCard(Playlist));
        Assert.Equal("disc1", await OnCard(Disc1));

        await Apply(await Plan(Game));

        Assert.Null(await Browse(Game));
    }

    [Fact]
    public async Task Cancelling_while_copying_removes_nothing()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var handler = Meanwhile(IsDownload, cancel.CancelAsync);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RemoveGame(handler, cancel.Token));

        await AssertAllThere();
        Assert.Empty(CopyFolders());
    }

    [Fact]
    public async Task Cancelling_after_the_copy_removes_nothing_and_keeps_no_copy()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => RemoveGame(AfterCopying(cancel.CancelAsync), cancel.Token));

        await AssertAllThere();
        Assert.Empty(CopyFolders());
    }

    [Fact]
    public async Task A_half_copy_that_cannot_be_deleted_is_named()
    {
        Assert.SkipWhen(!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess,
            "Root can delete from a folder that may not be written to.");
        FileStream? held = null;
        string? closed = null;
        var handler = new DroppingHandler(request =>
        {
            if (!IsDownload(request) || !request.RequestUri!.AbsolutePath.Contains("Disc%202")) return false;
            // Something on the PC keeps the first copy from going. On Windows a program, such as a virus scanner,
            // has it open. Linux deletes open files, so there its folder may not be written to.
            var first = Directory.EnumerateFiles(_pc, "Disc 1.chd", SearchOption.AllDirectories).Single();
            if (OperatingSystem.IsWindows())
            {
                held = new FileStream(first, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            else
            {
                closed = Path.GetDirectoryName(first)!;
                File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }

            return true;
        });

        try
        {
            var error = await Assert.ThrowsAsync<AnbernicException>(() => RemoveGame(handler));

            Assert.Contains($"An unfinished copy is still in {Assert.Single(CopyFolders())}.", error.Message);
        }
        finally
        {
            held?.Dispose();
            if (!OperatingSystem.IsWindows() && closed is not null)
                File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task A_file_written_while_the_menus_are_checked_stops_the_removal()
    {
        var handler = AfterCopying(() => Card(Playlist, "a newer playlist"));

        var error = await Assert.ThrowsAsync<AnbernicException>(() => RemoveGame(handler));

        Assert.Contains("has changed since", error.Message);
        Assert.Equal("a newer playlist", await OnCard(Playlist));
    }

    [Fact]
    public async Task A_file_rewritten_while_deleting_is_left()
    {
        var handler = Meanwhile(IsDelete, () => Card(Disc2, "a newer disc"));

        var result = await RemoveGame(handler);

        Assert.StartsWith("Removed 2 files (10 B) from mmc.", result);
        Assert.Contains("Left in place, changed since the removal was planned: mmc/ROMS/PS/Game/.hidden/Disc 2.chd.",
            result);
        Assert.Equal("a newer disc", await OnCard(Disc2));
        Assert.Null(await OnCard(Disc1));
        Assert.Null(await OnCard(Playlist));
    }

    [Fact]
    public async Task A_long_copy_keeps_the_handheld_unlocked()
    {
        var holding = false;
        var held = false;
        var renewals = 0;
        using var connected = await ConnectAsync(new InterferingHandler(async request =>
        {
            if (holding && request.RequestUri!.AbsolutePath.EndsWith("/api/auth")) renewals++;
            if (held || !IsDownload(request)) return;
            held = holding = true;
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            holding = false;
        }), renewEvery: TimeSpan.FromMilliseconds(100));
        var change = await connected.Planner.PlanAsync("mmc", [Game], true, Ct);

        await connected.Apply(change, Ct);

        // Asked while one file was still on its way, which is what a single big file needs.
        Assert.True(renewals > 0);
    }

    [Fact]
    public async Task A_session_lost_while_copying_removes_nothing()
    {
        var lost = false;
        var handler = new InterferingHandler(request =>
        {
            lost |= IsDownload(request);
            if (lost) request.Headers.Remove("X-muOS-Session");
            return Task.CompletedTask;
        });

        var error = await Assert.ThrowsAsync<AnbernicException>(() => RemoveGame(handler));

        Assert.Equal(ErrorKind.NeedsUnlock, error.Kind);
        Assert.Contains("Nothing on the handheld was changed", error.Message);
        await AssertAllThere();
    }

    [Fact]
    public async Task A_backup_folder_that_cannot_be_written_removes_nothing()
    {
        await File.WriteAllTextAsync(Path.Combine(_pc, "removed"), "in the way", Ct);
        var change = await Plan(Game);

        var error = await Assert.ThrowsAsync<AnbernicException>(() => Apply(change));

        Assert.Contains("Nothing on the handheld was changed", error.Message);
        await AssertAllThere();
    }

    [Fact]
    public async Task A_link_is_removed_without_what_it_points_to()
    {
        await Card("ROMS/Other/keep.bin", "keep");
        await dashboard.ExecAsync($"ln -s /mnt/mmc/ROMS/Other/keep.bin /mnt/mmc/{Game}/link");

        await Apply(await Plan(Game));

        await dashboard.ExecAsync($"test ! -L /mnt/mmc/{Game}/link");
        Assert.Null(await Browse(Game));
        Assert.Equal("keep", await OnCard("ROMS/Other/keep.bin"));
        Assert.DoesNotContain(
            Directory.EnumerateFiles(Path.Combine(_pc, "removed"), "*", SearchOption.AllDirectories),
            file => Path.GetFileName(file) is "link" or "keep.bin");
    }
}
